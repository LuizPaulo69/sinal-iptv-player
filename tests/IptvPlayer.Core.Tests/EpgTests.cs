using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using IptvPlayer.Core.Epg;
using IptvPlayer.Core.Xtream;

namespace IptvPlayer.Core.Tests;

public class XmltvTimeTests
{
    [Theory]
    [InlineData("20261128190000 -0300", "2026-11-28T22:00:00Z")]
    [InlineData("20261128190000", "2026-11-28T19:00:00Z")]
    [InlineData("202611281900 +0100", "2026-11-28T18:00:00Z")]
    [InlineData("20261128190000 +01:00", "2026-11-28T18:00:00Z")]
    [InlineData("  20261128190000 +0000  ", "2026-11-28T19:00:00Z")]
    public void ParsesXmltvTimes(string text, string utc) =>
        Assert.Equal(DateTimeOffset.Parse(utc), XmltvTime.Parse(text));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("amanhã")]
    [InlineData("2026112819")]
    [InlineData("20261340190000 +0000")]
    public void RejectsBadTimes(string? text) => Assert.Null(XmltvTime.Parse(text));
}

public class XmltvReaderTests
{
    [Fact]
    public void ReadsChannelsAndProgrammes()
    {
        var channels = new List<XmltvChannel>();
        var programmes = new List<XmltvProgramme>();
        var result = XmltvReader.Read(EpgSample.Stream(), channels.Add, programmes.Add);

        Assert.False(result.CutShort);
        Assert.Equal(5, result.Channels);
        Assert.Equal(10, result.Programmes); // the one without a channel and the one without a start are skipped
        Assert.Equal(["Arena Esportes 1", "Arena 1"], channels[0].Names);

        var futebol = programmes[0];
        Assert.Equal("Esporte.br", futebol.Channel);
        Assert.Equal("Futebol: Real Planalto x Atlético Cerrado", futebol.Title); // the Portuguese title wins
        Assert.Equal("Rodada decisiva & ao vivo.", futebol.Description);
        Assert.Equal(DateTimeOffset.Parse("2026-11-28T22:00:00Z"), futebol.Start);

        var mesa = programmes[1];
        Assert.Null(mesa.Stop);
        Assert.Equal("Os lances da rodada", mesa.Description); // the sub-title becomes the description's first line

        Assert.Contains(programmes, p => p.Title == "Jornal & Cia");
    }

    [Fact]
    public void KeepsWhatCameBeforeABrokenSpot()
    {
        var xml = EpgSample.Xml;
        var cut = xml[..xml.IndexOf("Gols da Rodada</title>", StringComparison.Ordinal)];
        var programmes = new List<XmltvProgramme>();
        var result = XmltvReader.Read(new MemoryStream(Encoding.UTF8.GetBytes(cut)), null, programmes.Add);

        Assert.True(result.CutShort);
        Assert.Equal(2, programmes.Count);
    }
}

public class ChannelNamesTests
{
    [Theory]
    [InlineData("BR: Cidade SP FHD", "cidade sp")]
    [InlineData("ESPORTE 2 HD", "esporte 2")]
    [InlineData("TV Brasil", "tv brasil")]
    [InlineData("Notícias 24 [H265]", "noticias 24")]
    [InlineData("HD", null)]
    [InlineData("  ", null)]
    public void ReducesNamesToWhatIdentifiesTheChannel(string name, string? key) => Assert.Equal(key, ChannelNames.Key(name));
}

public class TvGuideTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "iptv-guia-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (IOException) { }
    }

    [Fact]
    public async Task BuildsTheGuideForTheListChannels()
    {
        var guide = BuildSample();

        Assert.Equal(2, guide.ChannelCount);
        Assert.Equal(4, guide.ProgrammeCount);

        var (now, next) = guide.NowAndNext(EpgSample.Esportes, EpgSample.Now);
        Assert.Equal("Futebol: Real Planalto x Atlético Cerrado", now!.Title);
        Assert.Equal("Mesa Redonda", next!.Title);
        Assert.Equal(DateTimeOffset.Parse("2026-11-29T02:00:00Z"), next.Stop); // missing stop: the next start
        Assert.Equal("Rodada decisiva & ao vivo.", await now.GetDescriptionAsync());
        Assert.Equal("Os lances da rodada", await next.GetDescriptionAsync());
        Assert.Equal(0.6, now.Progress(DateTimeOffset.Parse("2026-11-28T23:30:00Z")), 3);

        var day = guide.Between(EpgSample.Esportes, EpgSample.Now.AddDays(-1), EpgSample.Now.AddDays(3));
        Assert.Equal(["Futebol: Real Planalto x Atlético Cerrado", "Mesa Redonda", "Gols da Rodada"], day.Select(p => p.Title));
    }

    [Fact]
    public async Task MatchesByNameWhenTheListHasNoEpgId()
    {
        var guide = BuildSample();
        var (now, _) = guide.NowAndNext(EpgSample.Noticias, EpgSample.Now);
        Assert.Equal("Jornal & Cia", now!.Title);
        Assert.Equal("Notícias da noite.", await now.GetDescriptionAsync());
    }

    [Fact]
    public void LeavesAmbiguousAndUnknownChannelsWithoutGuide()
    {
        var guide = BuildSample();
        Assert.False(guide.Covers(EpgSample.Repetido));
        Assert.False(guide.Covers(EpgSample.SemGuia));
        Assert.Equal((null, null), guide.NowAndNext(EpgSample.SemGuia, EpgSample.Now));
        Assert.Empty(guide.Between(EpgSample.SemGuia, EpgSample.Now, EpgSample.Now.AddDays(1)));
    }

    [Fact]
    public void ReadsGzipGuides()
    {
        var gz = Path.Combine(_dir, "guia.xml.gz");
        Directory.CreateDirectory(_dir);
        using (var file = File.Create(gz))
        using (var zip = new GZipStream(file, CompressionLevel.Fastest))
        {
            zip.Write(Encoding.UTF8.GetBytes(EpgSample.Xml));
        }

        var guide = GuideDownloader.Build(gz, EpgSample.Channels, new GuideStore(Path.Combine(_dir, "guia")), EpgSample.Now);
        Assert.Equal(4, guide.ProgrammeCount);
    }

    [Fact]
    public void KeepsOnlyTheNewestGuideFile()
    {
        var store = new GuideStore(Path.Combine(_dir, "guia"));
        var older = Build(store, EpgSample.Now.AddHours(-1));
        var newer = Build(store, EpgSample.Now);

        Assert.False(File.Exists(older.FilePath));
        Assert.Equal(newer.FilePath, store.LoadNewest()!.FilePath);
    }

    [Fact]
    public void SkipsADamagedGuideFile()
    {
        var store = new GuideStore(Path.Combine(_dir, "guia"));
        var good = Build(store, EpgSample.Now);
        File.WriteAllText(store.NewFilePath(EpgSample.Now.AddMinutes(5)), "isto não é um guia");

        Assert.Equal(good.FilePath, store.LoadNewest()!.FilePath);
    }

    [Fact]
    public void KnowsWhenItIsTimeToDownloadAgain()
    {
        var guide = BuildSample(); // fetched at EpgSample.Now; the last programme ends 03:00Z on the 29th
        Assert.False(guide.IsStale(EpgSample.Now.AddMinutes(30)));
        Assert.True(guide.IsStale(EpgSample.Now.AddHours(13)));
        Assert.True(guide.IsStale(EpgSample.Now.AddHours(2)));  // ends within 2 h and the download is over an hour old
        Assert.True(guide.IsStale(EpgSample.Now.AddHours(-1))); // the clock went back
    }

    [Fact]
    public async Task DownloadsFromTheXmltvAddress()
    {
        using var http = FakeHttp.Client(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(EpgSample.Xml, Encoding.UTF8, "application/xml"),
        }, out var handler);

        var guide = await GuideDownloader.DownloadAsync(http, EpgSample.Account, EpgSample.Channels,
            new GuideStore(Path.Combine(_dir, "guia")), EpgSample.Now);

        Assert.Equal(4, guide.ProgrammeCount);
        Assert.Equal("http://srv:8080/xmltv.php?username=u%20s&password=p%26w", handler.Requests.Single().AbsoluteUri);
        Assert.Empty(Directory.GetFiles(Path.Combine(_dir, "guia"), "*.tmp"));
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, "", "Este provedor não tem guia de programação.")]
    [InlineData(HttpStatusCode.Forbidden, "", "O provedor não liberou o guia de programação para esta conta.")]
    [InlineData(HttpStatusCode.OK, "", "O provedor não mandou o guia de programação.")]
    [InlineData(HttpStatusCode.OK, "<tv><programme start=\"20261128200000 +0000\" channel=\"outro\"><title>X</title></programme></tv>",
        "O guia do provedor não tem programação para os canais desta lista.")]
    public async Task ExplainsWhyThereIsNoGuide(HttpStatusCode code, string body, string message)
    {
        using var http = FakeHttp.Client(_ => FakeHttp.Status(code, body), out _);
        var error = await Assert.ThrowsAsync<EpgException>(() => GuideDownloader.DownloadAsync(http, EpgSample.Account,
            EpgSample.Channels, new GuideStore(Path.Combine(_dir, "guia")), EpgSample.Now));
        Assert.Equal(message, error.Message);
    }

    private TvGuide BuildSample() => Build(new GuideStore(Path.Combine(_dir, "guia")), EpgSample.Now);

    private TvGuide Build(GuideStore store, DateTimeOffset now)
    {
        Directory.CreateDirectory(_dir);
        var xml = Path.Combine(_dir, $"amostra-{Guid.NewGuid():N}.xml");
        File.WriteAllText(xml, EpgSample.Xml);
        return GuideDownloader.Build(xml, EpgSample.Channels, store, now);
    }
}

public class ChannelGuideApiTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 28, 19, 30, 0, TimeSpan.FromHours(-3));

    private static string B64(string s) => Convert.ToBase64String(Encoding.UTF8.GetBytes(s));

    private static string Listings(string items) => $$"""{"epg_listings":[{{items}}]}""";

    [Fact]
    public void ReadsBase64ListingsWithTimestamps()
    {
        var json = Listings($$"""
            {"id":"1","epg_id":"5","title":"{{B64("Futebol ao vivo")}}","lang":"pt","start":"2026-11-28 19:30:00",
             "end":"2026-11-28 21:30:00","description":"{{B64("Rodada decisiva")}}","channel_id":"esporte.br",
             "start_timestamp":"{{Start.ToUnixTimeSeconds()}}","stop_timestamp":{{Start.AddHours(2).ToUnixTimeSeconds()}}}
            """);
        using var doc = JsonDocument.Parse(json);
        var list = EpgListings.Parse(doc, null);

        var p = Assert.Single(list);
        Assert.Equal("Futebol ao vivo", p.Title);
        Assert.Equal("Rodada decisiva", p.Description);
        Assert.Equal(Start, p.Start);
        Assert.Equal(Start.AddHours(2), p.Stop);
    }

    [Fact]
    public void FallsBackToTheTextTimesInTheServerZone()
    {
        using var doc = JsonDocument.Parse(Listings("""{"title":"Mesa","start":"2026-11-28 21:30:00","end":"2026-11-28 23:00:00"}"""));
        var p = Assert.Single(EpgListings.Parse(doc, TimeSpan.FromHours(-3)));
        Assert.Equal("Mesa", p.Title); // not base64: kept as it came
        Assert.Equal(new DateTimeOffset(2026, 11, 28, 21, 30, 0, TimeSpan.FromHours(-3)), p.Start);
    }

    [Fact]
    public void SortsAndDropsBrokenOrRepeatedListings()
    {
        var a = Start.ToUnixTimeSeconds();
        var json = Listings($$"""
            {"title":"{{B64("Segundo")}}","start_timestamp":{{a + 7200}},"stop_timestamp":{{a + 9000}}},
            {"title":"{{B64("Primeiro")}}","start_timestamp":{{a}},"stop_timestamp":{{a + 7200}}},
            {"title":"{{B64("Repetido")}}","start_timestamp":{{a}},"stop_timestamp":{{a + 3600}}},
            {"title":"{{B64("Sem fim")}}","start_timestamp":{{a}}},
            {"title":"{{B64("Ao contrário")}}","start_timestamp":{{a + 100}},"stop_timestamp":{{a}}}
            """);
        using var doc = JsonDocument.Parse(json);
        Assert.Equal(["Primeiro", "Segundo"], EpgListings.Parse(doc, null).Select(p => p.Title));
    }

    [Fact]
    public async Task AsksForTheShortGuideWhenTheFullOneIsEmpty()
    {
        var a = Start.ToUnixTimeSeconds();
        using var http = FakeHttp.Client(uri => uri.Query.Contains("get_simple_data_table")
            ? FakeHttp.Json("""{"epg_listings":[]}""")
            : FakeHttp.Json(Listings($$"""{"title":"{{B64("Jornal")}}","start_timestamp":{{a}},"stop_timestamp":{{a + 1800}}}""")),
            out var handler);
        var client = new XtreamClient(http, new XtreamAccount("http://srv", "u", "p"));

        var list = await client.GetChannelGuideAsync(42, null);

        Assert.Equal("Jornal", Assert.Single(list).Title);
        Assert.Contains("action=get_simple_data_table&stream_id=42", handler.Requests[0].Query);
        Assert.Contains("action=get_short_epg&stream_id=42&limit=20", handler.Requests[1].Query);
    }

    [Fact]
    public async Task LearnsTheServerClockOffsetAtLogin()
    {
        var utc = new DateTimeOffset(2026, 11, 28, 23, 42, 7, TimeSpan.Zero);
        using var http = FakeHttp.Client(_ => FakeHttp.Json($$$"""
            {"user_info":{"auth":1,"status":"Active"},
             "server_info":{"timezone":"America/Sao_Paulo","timestamp_now":{{{utc.ToUnixTimeSeconds()}}},"time_now":"2026-11-28 20:42:09"}}
            """), out _);
        var info = await new XtreamClient(http, new XtreamAccount("http://srv", "u", "p")).LoginAsync();
        Assert.Equal(TimeSpan.FromHours(-3), info.ServerUtcOffset);
    }
}

public class ScheduleAndTextTests
{
    private static readonly DateTimeOffset T = new(2026, 11, 28, 20, 0, 0, TimeSpan.Zero);

    [Fact]
    public void FindsNowAndNextAcrossGaps()
    {
        var list = new List<Programme>
        {
            new(T, T.AddHours(1), "A"),
            new(T.AddHours(2), T.AddHours(3), "B"),
        };
        Assert.Equal(("A", "B"), Titles(Schedule.NowAndNext(list, T.AddMinutes(10))));
        Assert.Equal((null, "B"), Titles(Schedule.NowAndNext(list, T.AddMinutes(90))));
        Assert.Equal((null, "A"), Titles(Schedule.NowAndNext(list, T.AddHours(-1))));
        Assert.Equal((null, null), Titles(Schedule.NowAndNext(list, T.AddHours(5))));
        Assert.Equal((null, null), Titles(Schedule.NowAndNext([], T)));
    }

    [Theory]
    [InlineData(48, "faltam 48 min")]
    [InlineData(70, "faltam 1h10")]
    [InlineData(120, "faltam 2h")]
    [InlineData(0.5, "termina agora")]
    public void SaysHowMuchIsLeft(double minutes, string text) => Assert.Equal(text, EpgText.Remaining(TimeSpan.FromMinutes(minutes)));

    [Fact]
    public void NamesTheDays()
    {
        var today = new DateOnly(2026, 11, 28);
        Assert.Equal("Hoje", EpgText.Day(today, today));
        Assert.Equal("Amanhã", EpgText.Day(today.AddDays(1), today));
        Assert.Equal("Ontem", EpgText.Day(today.AddDays(-1), today));
        Assert.Equal("seg., 30/11", EpgText.Day(today.AddDays(2), today));
    }

    [Fact]
    public void WritesTheTimeRange() =>
        Assert.Equal("20:00 – 21:30", EpgText.Range(new Programme(T, T.AddMinutes(90), "X"), TimeZoneInfo.Utc));

    private static (string?, string?) Titles((Programme? Now, Programme? Next) pair) => (pair.Now?.Title, pair.Next?.Title);
}

internal static class EpgSample
{
    public static readonly DateTimeOffset Now = new(2026, 11, 28, 20, 42, 0, TimeSpan.FromHours(-3));

    public static readonly XtreamAccount Account = new("http://srv:8080", "u s", "p&w");

    public static readonly LiveChannel Esportes = new(1, "Arena Esportes 1 FHD", 1, "1", null, "esporte.br", false);
    public static readonly LiveChannel Noticias = new(2, "BR: Notícias 24 HD", 2, "1", null, null, false);
    public static readonly LiveChannel Repetido = new(3, "Canal Repetido", 3, "1", null, "", false);
    public static readonly LiveChannel SemGuia = new(4, "Sem Guia", 4, "1", null, "naoexiste", false);
    public static readonly LiveChannel[] Channels = [Esportes, Noticias, Repetido, SemGuia];

    public const string Xml = """
        <?xml version="1.0" encoding="UTF-8"?>
        <!DOCTYPE tv SYSTEM "xmltv.dtd">
        <tv generator-info-name="teste">
          <channel id="Esporte.br"><display-name>Arena Esportes 1</display-name><display-name lang="pt">Arena 1</display-name><icon src="http://x/logo.png"/></channel>
          <channel id="noticias.br"><display-name>Notícias 24</display-name></channel>
          <channel id="dup1"><display-name>Canal Repetido</display-name></channel>
          <channel id="dup2"><display-name>Canal Repetido</display-name></channel>
          <channel id="outro"><display-name>Fora da Lista</display-name></channel>
          <programme start="20261128190000 -0300" stop="20261128213000 -0300" channel="Esporte.br">
            <title lang="en">Football</title>
            <title lang="pt">Futebol: Real Planalto x Atlético Cerrado</title>
            <desc lang="pt"><![CDATA[Rodada decisiva & ao vivo.]]></desc>
            <category lang="pt">Esporte</category>
          </programme>
          <programme start="20261128213000 -0300" channel="esporte.BR">
            <title>Mesa Redonda</title>
            <sub-title>Os lances da rodada</sub-title>
          </programme>
          <programme start="20261128230000 -0300" stop="20261129000000 -0300" channel="Esporte.br"><title>Gols da Rodada</title></programme>
          <programme start="20261128230000 -0300" stop="20261129000000 -0300" channel="Esporte.br"><title>Gols da Rodada (repetido)</title></programme>
          <programme start="20261120100000 +0000" stop="20261120110000 +0000" channel="Esporte.br"><title>Muito antigo</title></programme>
          <programme start="20261228100000 +0000" stop="20261228110000 +0000" channel="Esporte.br"><title>Muito longe</title></programme>
          <programme start="20261128200000 -0300" stop="20261128210000 -0300" channel="noticias.br"><title>Jornal &amp; Cia</title><desc>Notícias da noite.</desc></programme>
          <programme start="20261128200000 -0300" stop="20261128210000 -0300" channel="outro"><title>Não deve entrar</title></programme>
          <programme start="20261128200000 -0300" stop="20261128210000 -0300" channel="dup1"><title>Ambíguo</title></programme>
          <programme start="20261128200000 -0300" stop="20261128210000 -0300" channel="dup2"><title>Ambíguo 2</title></programme>
          <programme start="20261128200000 -0300" stop="20261128210000 -0300"><title>Sem canal</title></programme>
          <programme stop="20261128210000 -0300" channel="Esporte.br"><title>Sem início</title></programme>
        </tv>
        """;

    public static Stream Stream() => new MemoryStream(Encoding.UTF8.GetBytes(Xml));
}
