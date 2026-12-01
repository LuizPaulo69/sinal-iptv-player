using System.Net;
using System.Text;
using System.Text.Json;
using IptvPlayer.Core.Epg;
using IptvPlayer.Core.Library;
using IptvPlayer.Core.Settings;
using IptvPlayer.Core.Vod;
using IptvPlayer.Core.Xtream;

namespace IptvPlayer.Core.Tests;

public class AppSettingsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "iptv-config-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (IOException) { }
    }

    [Fact]
    public void ByDefaultOnlyTheBufferGoesToVlc()
    {
        var s = new AppSettings();
        Assert.Equal([":network-caching=2000"], s.MediaOptions());
        Assert.True(s.HardwareDecoding);
        Assert.True(s.AutoNextEpisode);
        Assert.True(s.CheckForUpdates);
        Assert.False(s.PlayLastChannelOnStart);
        Assert.Equal(AppSettings.DirectSound, s.AudioOutput);
    }

    [Fact]
    public void TurnsEveryChoiceIntoAVlcOption()
    {
        var s = new AppSettings
        {
            BufferMs = 5000,
            HardwareDecoding = false,
            AudioLanguage = "pt",
            SubtitleLanguage = AppSettings.SubtitlesOff,
        };
        Assert.Equal([":network-caching=5000", ":avcodec-hw=none", ":audio-language=pt", ":sub-language=none"], s.MediaOptions());
    }

    [Fact]
    public void PutsOddValuesBackInRange()
    {
        var s = new AppSettings
        {
            BufferMs = 10,
            AudioOutput = " WASAPI ",
            AudioLanguage = "PT",
            SubtitleLanguage = "fr",
            NewestVersion = "nova",
            NewestVersionUrl = "https://example.com",
        };
        s.Normalize();
        Assert.Equal(300, s.BufferMs);
        Assert.Equal(AppSettings.WindowsAudio, s.AudioOutput);
        Assert.Equal("pt", s.AudioLanguage);
        Assert.Equal("", s.SubtitleLanguage);
        Assert.Null(s.NewestVersion);
        Assert.Null(s.NewestVersionUrl);

        s.BufferMs = 999_999;
        s.AudioOutput = "alsa";
        s.AudioLanguage = AppSettings.SubtitlesOff; // "never" makes sense only for subtitles
        s.SubtitleLanguage = "NONE";
        s.Normalize();
        Assert.Equal(60_000, s.BufferMs);
        Assert.Equal(AppSettings.DirectSound, s.AudioOutput);
        Assert.Equal("", s.AudioLanguage);
        Assert.Equal(AppSettings.SubtitlesOff, s.SubtitleLanguage);
    }

    [Fact]
    public void SavesAndReadsBack()
    {
        var store = new SettingsStore(Path.Combine(_dir, "configuracoes.json"));
        Assert.Equal(AppSettings.DefaultBufferMs, store.Load().BufferMs); // no file yet

        var at = new DateTimeOffset(2026, 12, 1, 18, 0, 0, TimeSpan.FromHours(-3));
        store.Save(new AppSettings
        {
            BufferMs = 10000,
            HardwareDecoding = false,
            AudioOutput = AppSettings.WindowsAudio,
            AudioLanguage = "en",
            SubtitleLanguage = "pt",
            AutoNextEpisode = false,
            PlayLastChannelOnStart = true,
            CheckForUpdates = false,
            LastUpdateCheck = at,
            NewestVersion = "0.6.0",
            NewestVersionUrl = ReleaseCheck.ProjectUrl + "/releases/tag/v0.6.0",
        });

        var back = store.Load();
        Assert.Equal(10000, back.BufferMs);
        Assert.False(back.HardwareDecoding);
        Assert.Equal(AppSettings.WindowsAudio, back.AudioOutput);
        Assert.Equal("en", back.AudioLanguage);
        Assert.Equal("pt", back.SubtitleLanguage);
        Assert.False(back.AutoNextEpisode);
        Assert.True(back.PlayLastChannelOnStart);
        Assert.False(back.CheckForUpdates);
        Assert.Equal(at, back.LastUpdateCheck);
        Assert.Equal("0.6.0", back.NewestVersion);
        Assert.Contains("\"bufferMs\": 10000", File.ReadAllText(store.FilePath));
    }

    [Fact]
    public void ADamagedOrHandEditedFileNeverStopsTheApp()
    {
        Directory.CreateDirectory(_dir);
        var path = Path.Combine(_dir, "configuracoes.json");
        var store = new SettingsStore(path);

        File.WriteAllText(path, "{ isto não é json");
        Assert.Equal(AppSettings.DefaultBufferMs, store.Load().BufferMs);

        File.WriteAllText(path, """{"bufferMs": 5, "audioLanguage": "klingon", "audioOutput": null, "campoNovo": 1}""");
        var s = store.Load();
        Assert.Equal(300, s.BufferMs);
        Assert.Equal("", s.AudioLanguage);
        Assert.Equal(AppSettings.DirectSound, s.AudioOutput);
        Assert.True(s.AutoNextEpisode); // missing: the default

        // Saved by Notepad, with the UTF-8 mark at the start.
        File.WriteAllText(path, """{"bufferMs": 10000, "autoNextEpisode": false}""", new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        s = store.Load();
        Assert.Equal(10000, s.BufferMs);
        Assert.False(s.AutoNextEpisode);
    }
}

public class UpdateVersionTests
{
    [Theory]
    [InlineData("v0.5.0", "0.5.0")]
    [InlineData("0.5", "0.5.0")]
    [InlineData(" V1.2.3-beta ", "1.2.3")]
    [InlineData("v2.0.1+build7", "2.0.1")]
    public void ReadsTagsAndVersions(string text, string expected) =>
        Assert.Equal(Version.Parse(expected), UpdateVersion.Parse(text));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("nova")]
    [InlineData("v")]
    [InlineData("1")]
    public void RejectsWhatIsNotAVersion(string? text) => Assert.Null(UpdateVersion.Parse(text));

    [Theory]
    [InlineData("0.5.1", "0.5.0", true)]
    [InlineData("0.6", "0.5.9", true)]
    [InlineData("1.0.0", "0.9.9", true)]
    [InlineData("0.5.0", "0.5.0", false)]
    [InlineData("0.5", "0.5.0", false)]
    [InlineData("0.4.9", "0.5.0", false)]
    public void ComparesVersions(string candidate, string current, bool newer) =>
        Assert.Equal(newer, UpdateVersion.IsNewer(Version.Parse(candidate), Version.Parse(current)));

    [Fact]
    public void WritesThreeNumbers() => Assert.Equal("0.5.0", UpdateVersion.Text(new Version(0, 5)));
}

public class ReleaseCheckTests
{
    private static ReleaseInfo? Parse(string json) => ReleaseCheck.Parse(JsonDocument.Parse(json));

    [Fact]
    public void ReadsTheLatestRelease()
    {
        var release = Parse($$"""{"tag_name":"v0.6.0","name":"Sinal IPTV Player 0.6.0","html_url":"{{ReleaseCheck.ProjectUrl}}/releases/tag/v0.6.0","draft":false,"prerelease":false}""");
        Assert.Equal(new Version(0, 6, 0), release!.Version);
        Assert.Equal(ReleaseCheck.ProjectUrl + "/releases/tag/v0.6.0", release.PageUrl);
    }

    [Fact]
    public void LeavesOutDraftsAndPreviews()
    {
        Assert.Null(Parse("""{"tag_name":"v0.6.0","draft":true}"""));
        Assert.Null(Parse("""{"tag_name":"v0.6.0","prerelease":true}"""));
        Assert.Null(Parse("""{"tag_name":"sem-numero"}"""));
        Assert.Null(Parse("""[]"""));
    }

    [Fact]
    public void OnlyOpensPagesOfTheProject()
    {
        var release = Parse("""{"tag_name":"v0.7.0","html_url":"https://outro-site.example/baixe-aqui"}""");
        Assert.Equal(ReleaseCheck.ProjectUrl + "/releases/latest", release!.PageUrl);
        Assert.Equal(new Version(0, 8, 0), Parse("""{"name":"v0.8.0"}""")!.Version); // no tag: the name
    }

    [Fact]
    public async Task AsksGitHubWithAUserAgentAndNothingElse()
    {
        var handler = new RecordingHttp(_ => FakeHttp.Json($$"""{"tag_name":"v0.6.0","html_url":"{{ReleaseCheck.ProjectUrl}}/releases/tag/v0.6.0"}"""));
        using var http = new HttpClient(handler);
        var release = await ReleaseCheck.GetLatestAsync(http, ReleaseCheck.LatestReleaseApi, "0.5.0", CancellationToken.None);

        Assert.Equal(new Version(0, 6, 0), release!.Version);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(ReleaseCheck.LatestReleaseApi, request.RequestUri!.ToString());
        Assert.Equal("SinalIPTVPlayer/0.5.0", request.Headers.UserAgent.ToString());
        Assert.Null(request.Content);
    }

    [Fact]
    public async Task NoReleaseYetIsNotAnError()
    {
        using var http = new HttpClient(new RecordingHttp(_ => FakeHttp.Status(HttpStatusCode.NotFound)));
        Assert.Null(await ReleaseCheck.GetLatestAsync(http, ReleaseCheck.LatestReleaseApi, "0.5.0", CancellationToken.None));
    }

    [Fact]
    public async Task ARefusalIsAnError()
    {
        using var http = new HttpClient(new RecordingHttp(_ => FakeHttp.Status(HttpStatusCode.Forbidden, "rate limit")));
        await Assert.ThrowsAsync<HttpRequestException>(() =>
            ReleaseCheck.GetLatestAsync(http, ReleaseCheck.LatestReleaseApi, "0.5.0", CancellationToken.None));
    }

    private sealed class RecordingHttp(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request);
            return Task.FromResult(respond(request));
        }
    }
}

public class GuideShiftTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "iptv-ajuste-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (IOException) { }
    }

    private TvGuide Build()
    {
        Directory.CreateDirectory(_dir);
        var xml = Path.Combine(_dir, "amostra.xml");
        File.WriteAllText(xml, EpgSample.Xml);
        return GuideDownloader.Build(xml, EpgSample.Channels, new GuideStore(Path.Combine(_dir, "guia")), EpgSample.Now);
    }

    [Fact]
    public async Task MovesEveryTimeOfTheGuide()
    {
        var guide = Build();
        var at = new DateTimeOffset(2026, 11, 28, 21, 45, 0, TimeSpan.FromHours(-3));
        Assert.Equal("Mesa Redonda", guide.NowAndNext(EpgSample.Esportes, at).Now!.Title);

        // The provider wrote the times one hour early: +1 h puts the match (19:00-21:30) at 20:00-22:30.
        var shifted = guide.WithShift(TimeSpan.FromHours(1));
        var (now, next) = shifted.NowAndNext(EpgSample.Esportes, at);
        Assert.Equal("Futebol: Real Planalto x Atlético Cerrado", now!.Title);
        Assert.Equal(new DateTimeOffset(2026, 11, 28, 20, 0, 0, TimeSpan.FromHours(-3)), now.Start);
        Assert.Equal(new DateTimeOffset(2026, 11, 28, 22, 30, 0, TimeSpan.FromHours(-3)), now.Stop);
        Assert.Equal("Mesa Redonda", next!.Title);
        Assert.Equal("Rodada decisiva & ao vivo.", await now.GetDescriptionAsync()); // the description still comes from the file

        var evening = shifted.Between(EpgSample.Esportes, at, at.AddHours(1));
        Assert.Equal(["Futebol: Real Planalto x Atlético Cerrado", "Mesa Redonda"], evening.Select(p => p.Title));
    }

    [Fact]
    public void AShiftReplacesThePreviousOneInsteadOfAddingUp()
    {
        var guide = Build();
        var back = guide.WithShift(TimeSpan.FromHours(2)).WithShift(TimeSpan.Zero);
        Assert.Equal(TimeSpan.Zero, back.Shift);
        Assert.Equal(guide.NowAndNext(EpgSample.Esportes, EpgSample.Now).Now!.Start,
                     back.NowAndNext(EpgSample.Esportes, EpgSample.Now).Now!.Start);
        Assert.Same(guide, guide.WithShift(TimeSpan.Zero));
        Assert.True(back.Covers(EpgSample.Noticias));
    }

    [Fact]
    public void ShiftsTheProgrammesOfThePanelToo()
    {
        var start = new DateTimeOffset(2026, 11, 28, 20, 0, 0, TimeSpan.Zero);
        IReadOnlyList<Programme> list = [new(start, start.AddHours(1), "Jornal") { Description = "Notícias" }];
        Assert.Same(list, Schedule.Shifted(list, TimeSpan.Zero));

        var moved = Schedule.Shifted(list, TimeSpan.FromMinutes(-90));
        Assert.Equal(start.AddMinutes(-90), moved[0].Start);
        Assert.Equal(start.AddMinutes(-30), moved[0].Stop);
        Assert.Equal("Notícias", moved[0].Description);
    }

    [Theory]
    [InlineData(0, "Sem ajuste")]
    [InlineData(60, "+1 h")]
    [InlineData(30, "+30 min")]
    [InlineData(-150, "−2 h 30 min")]
    [InlineData(-720, "−12 h")]
    public void SaysTheCorrection(int minutes, string text) => Assert.Equal(text, EpgText.Shift(minutes));
}

public class HiddenCategoryTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "iptv-perfil-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (IOException) { }
    }

    private static LiveChannel Ch(long id, string name, string cat, params string[] extra) =>
        new(id, name, id, cat, null, null, false) { ExtraCategoryIds = extra };

    private static readonly Catalog Sample = new(
        [new LiveCategory("1", "Abertos"), new LiveCategory("2", "Esportes"), new LiveCategory("9", "Adultos")],
        [
            Ch(1, "Cidade SP", "1"),
            Ch(2, "Esporte HD", "2"),
            Ch(3, "SportMais", "2", "1"),
            Ch(4, "Canal perdido", "99"),
            Ch(5, "Noite HD", "9"),
        ],
        DateTimeOffset.UnixEpoch);

    [Fact]
    public void AChannelGoesAwayOnlyWhenAllItsCategoriesAreHidden()
    {
        HashSet<string> hidden = ["2"];
        Assert.True(Sample.IsShown(Sample.Find(1)!, hidden));
        Assert.False(Sample.IsShown(Sample.Find(2)!, hidden));
        Assert.True(Sample.IsShown(Sample.Find(3)!, hidden)); // also in "Abertos"
        Assert.True(Sample.IsShown(Sample.Find(4)!, hidden)); // in "Sem categoria"
        Assert.False(Sample.IsShown(Sample.Find(4)!, new HashSet<string> { Catalog.OrphanCategoryId }));
        Assert.False(Sample.IsShown(Sample.Find(3)!, new HashSet<string> { "1", "2" }));
    }

    [Fact]
    public void TheSearchLeavesHiddenCategoriesOut()
    {
        Assert.Equal(["SportMais", "Esporte HD"], Sample.Search("sport", 10).Select(c => c.Name)); // word start first
        Assert.Equal(["SportMais"], Sample.Search("sport", 10, new HashSet<string> { "2" }).Select(c => c.Name));
        Assert.Empty(Sample.Search("noite", 10, new HashSet<string> { "9" }));
        Assert.Single(Sample.Search("noite", 10, new HashSet<string>()));
    }

    [Fact]
    public void WorksTheSameForMoviesAndSeries()
    {
        var movies = new VodCatalog<Movie>(
            [new VodCategory("10", "Ação"), new VodCategory("11", "Lançamentos"), new VodCategory("12", "Adultos")],
            [
                new Movie(1, "Corrida Final", "10", null, null, "mp4", 2024, null) { ExtraCategoryIds = ["11"] },
                new Movie(2, "Corrida Noturna", "12", null, null, "mp4", 2024, null),
            ],
            DateTimeOffset.UnixEpoch);
        HashSet<string> hidden = ["12", "11"];
        Assert.True(movies.IsShown(movies.Find(1)!, hidden));
        Assert.False(movies.IsShown(movies.Find(2)!, hidden));
        Assert.Equal(["Corrida Final"], movies.Search("corrida", 10, hidden).Select(m => m.Name));
    }

    [Fact]
    public void TheProfileKeepsHiddenCategoriesAndTheGuideCorrection()
    {
        var store = new ProfileStore(Path.Combine(_dir, "perfil.json"));
        var p = new Profile { GuideShiftMinutes = -180 };
        p.HiddenLiveCategories.Add("9");
        p.HiddenMovieCategories.Add("12");
        p.HiddenSeriesCategories.AddRange(["30", "31"]);
        store.Write(ProfileStore.Snapshot(p));

        var back = store.Load();
        Assert.Equal(["9"], back.HiddenLiveCategories);
        Assert.Equal(["12"], back.HiddenMovieCategories);
        Assert.Equal(["30", "31"], back.HiddenSeriesCategories);
        Assert.Equal(-180, back.GuideShiftMinutes);
    }

    [Fact]
    public void AnOldOrEditedProfileStillOpens()
    {
        Directory.CreateDirectory(_dir);
        var path = Path.Combine(_dir, "perfil.json");
        File.WriteAllText(path, """{"favorites":null,"recents":[],"hiddenLiveCategories":null,"guideShiftMinutes":99999,"volume":40}""", Encoding.UTF8);

        var p = new ProfileStore(path).Load();
        Assert.Empty(p.Favorites);
        Assert.Empty(p.HiddenLiveCategories);
        Assert.Empty(p.HiddenMovieCategories);
        Assert.Equal(Profile.MaxGuideShiftMinutes, p.GuideShiftMinutes);
        Assert.Equal(40, p.Volume);
    }
}
