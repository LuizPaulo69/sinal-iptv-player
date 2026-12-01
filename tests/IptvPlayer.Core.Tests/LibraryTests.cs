using System.Net;
using IptvPlayer.Core.Library;
using IptvPlayer.Core.Xtream;

namespace IptvPlayer.Core.Tests;

public class TextSearchTests
{
    [Theory]
    [InlineData("São Paulo HD", "sao paulo hd")]
    [InlineData("  CIDADE   SP 4K ", "cidade sp 4k")]
    [InlineData("TV+ NOVELAS", "tv novelas")]
    [InlineData("ESPORTE2 [FHD]", "esporte2 fhd")]
    [InlineData("Ação & Aventura", "acao aventura")]
    [InlineData("", "")]
    [InlineData(null, "")]
    [InlineData("***", "")]
    public void Normalizes(string? input, string expected)
    {
        Assert.Equal(expected, TextSearch.Normalize(input));
    }
}

public class CatalogTests
{
    private static LiveChannel Ch(long id, string name, string cat, params string[] extra) =>
        new(id, name, id, cat, null, null, false) { ExtraCategoryIds = extra };

    private static readonly Catalog Sample = new(
        [new LiveCategory("1", "Abertos"), new LiveCategory("2", "Esportes"), new LiveCategory("3", "Vazia")],
        [
            Ch(1, "CIDADE SP 4K", "1"),
            Ch(2, "ESPORTE HD", "2"),
            Ch(3, "ESPORTE 2 HD", "2"),
            Ch(4, "Cidade São Paulo", "1"),
            Ch(5, "SportMais", "2", "1"),
            Ch(6, "Canal perdido", "99"),
            Ch(7, "ESPORTE2 SD", "2"),
        ],
        DateTimeOffset.UnixEpoch);

    [Fact]
    public void Groups_channels_by_category_including_extra_ones()
    {
        Assert.Equal([1L, 4, 5], Sample.InCategory("1").Select(c => c.StreamId));
        Assert.Equal([2L, 3, 5, 7], Sample.InCategory("2").Select(c => c.StreamId));
        Assert.Equal(3, Sample.CountIn("1"));
        Assert.Empty(Sample.InCategory("3"));
    }

    [Fact]
    public void Hides_empty_categories_and_collects_orphans()
    {
        Assert.Equal(["1", "2", Catalog.OrphanCategoryId], Sample.VisibleCategories.Select(c => c.Id));
        Assert.Equal([6L], Sample.InCategory(Catalog.OrphanCategoryId).Select(c => c.StreamId));
        Assert.Equal("Sem categoria", Sample.CategoryName(Catalog.OrphanCategoryId));
    }

    [Fact]
    public void Finds_by_id()
    {
        Assert.Equal("SportMais", Sample.Find(5)?.Name);
        Assert.Null(Sample.Find(42));
    }

    [Theory]
    [InlineData("cidade", new long[] { 1, 4 })]
    [InlineData("sao paulo", new long[] { 4 })]
    [InlineData("SÃO PAULO", new long[] { 4 })]
    [InlineData("esporte 2", new long[] { 3, 7 })]
    [InlineData("esporte2", new long[] { 7, 3 })]
    [InlineData("hd esporte", new long[] { 2, 3 })]
    [InlineData("xyz", new long[0])]
    [InlineData("   ", new long[0])]
    public void Searches_ignoring_case_accents_and_spaces(string query, long[] expected)
    {
        Assert.Equal(expected, Sample.Search(query).Select(c => c.StreamId));
    }

    [Fact]
    public void Word_start_matches_come_first()
    {
        // "sp" starts a word in "CIDADE SP 4K" and sits inside "ESPORTE"/"SportMais" words.
        var ids = Sample.Search("sp").Select(c => c.StreamId).ToList();

        Assert.Equal(1L, ids[0]);
        Assert.Contains(5L, ids);
        Assert.Contains(2L, ids);
        Assert.True(ids.IndexOf(5) < ids.IndexOf(2), "SportMais (word start) before ESPORTE (inside the word)");
    }

    [Fact]
    public void Search_respects_the_limit()
    {
        Assert.Single(Sample.Search("e", max: 1));
    }
}

public class CatalogStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "iptv-lista-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public async Task Saves_and_loads_everything_back()
    {
        var store = new CatalogStore(Path.Combine(_dir, "lista.json"));
        var account = new AccountInfo("Active", DateTimeOffset.FromUnixTimeSeconds(1893456000), false, 2, 0, ["m3u8", "ts"]);
        var catalog = new Catalog(
            [new LiveCategory("1", "Abertos"), new LiveCategory("2", "Esportes")],
            [
                new LiveChannel(10, "Canal Á", 1, "1", "http://img/a.png", "a.br", true) { ExtraCategoryIds = ["2"] },
                new LiveChannel(11, "Canal B", null, "2", null, null, false),
            ],
            new DateTimeOffset(2026, 11, 28, 6, 0, 0, TimeSpan.FromHours(-3)),
            account);

        await store.SaveAsync(catalog);
        var loaded = await store.LoadAsync();

        Assert.NotNull(loaded);
        Assert.Equal(catalog.FetchedAt, loaded.FetchedAt);
        Assert.Equal(catalog.Categories, loaded.Categories);
        Assert.Equal(2, loaded.Channels.Count);
        var a = loaded.Find(10)!;
        Assert.Equal(("Canal Á", 1L, "1", "http://img/a.png", "a.br", true), (a.Name, a.Number!.Value, a.CategoryId, a.LogoUrl, a.EpgChannelId, a.HasArchive));
        Assert.Equal(["2"], a.ExtraCategoryIds);
        Assert.Equal([10L, 11], loaded.InCategory("2").Select(c => c.StreamId));
        Assert.Equal(account.ExpiresAt, loaded.Account!.ExpiresAt);
        Assert.Equal(2, loaded.Account.MaxConnections);
        Assert.Equal(["m3u8", "ts"], loaded.Account.AllowedOutputFormats);
    }

    [Fact]
    public async Task Missing_or_broken_file_loads_as_null()
    {
        var store = new CatalogStore(Path.Combine(_dir, "lista.json"));
        Assert.Null(await store.LoadAsync());

        Directory.CreateDirectory(_dir);
        await File.WriteAllTextAsync(store.FilePath, "{ quebrado");
        Assert.Null(await store.LoadAsync());
    }
}

public class CatalogLoaderTests
{
    private static readonly XtreamAccount Account = new("http://srv.test", "u", "p");

    private const string Categories = """[{"category_id":"1","category_name":"Abertos"},{"category_id":"2","category_name":"Esportes"}]""";

    [Fact]
    public async Task Uses_the_full_list_when_the_panel_sends_it()
    {
        var client = new XtreamClient(FakeHttp.Client(uri =>
        {
            var q = uri.Query;
            if (q.Contains("get_live_categories")) return FakeHttp.Json(Categories);
            if (q.Contains("get_live_streams") && !q.Contains("category_id"))
                return FakeHttp.Json("""[{"stream_id":1,"name":"A","category_id":"1"},{"stream_id":2,"name":"B","category_id":"2","category_ids":[2,1]}]""");
            return FakeHttp.Status(HttpStatusCode.NotFound);
        }, out var http), Account);

        var catalog = await CatalogLoader.LoadAsync(client, null);

        Assert.Equal(2, catalog.Channels.Count);
        Assert.Equal([1L, 2], catalog.InCategory("1").Select(c => c.StreamId));
        Assert.DoesNotContain(http.Requests, r => r.Query.Contains("category_id="));
    }

    [Fact]
    public async Task Falls_back_to_one_category_at_a_time()
    {
        var client = new XtreamClient(FakeHttp.Client(uri =>
        {
            var q = uri.Query;
            if (q.Contains("get_live_categories")) return FakeHttp.Json(Categories);
            // Channel 3 lives in category 2 and is also listed under 1 (category_ids), so both answers carry it.
            if (q.Contains("category_id=1")) return FakeHttp.Json("""[{"stream_id":1,"name":"A","category_id":"1"},{"stream_id":3,"name":"C","category_id":"2","category_ids":[2,1]}]""");
            if (q.Contains("category_id=2")) return FakeHttp.Json("""[{"stream_id":2,"name":"B","category_id":"2"},{"stream_id":3,"name":"C","category_id":"2","category_ids":[2,1]}]""");
            return FakeHttp.Status(HttpStatusCode.ServiceUnavailable); // the full list is refused
        }, out _), Account);
        var reports = new List<CatalogProgress>();

        var catalog = await CatalogLoader.LoadAsync(client, null, new SyncProgress<CatalogProgress>(reports.Add));

        Assert.Equal([1L, 3, 2], catalog.Channels.Select(c => c.StreamId));
        Assert.Equal([1L, 3], catalog.InCategory("1").Select(c => c.StreamId));
        Assert.Equal([3L, 2], catalog.InCategory("2").Select(c => c.StreamId));
        Assert.Contains(reports, r => r.CategoriesTotal == 2 && r.CategoriesDone == 2);
    }

    [Fact]
    public async Task Login_problems_are_not_hidden_by_the_fallback()
    {
        var client = new XtreamClient(FakeHttp.Client(_ => FakeHttp.Status(HttpStatusCode.Forbidden), out _), Account);

        var e = await Assert.ThrowsAsync<XtreamException>(() => CatalogLoader.LoadAsync(client, null));

        Assert.Equal(XtreamErrorKind.AccessDenied, e.Kind);
    }

    [Fact]
    public async Task Reports_download_progress_for_the_full_list()
    {
        var big = "[" + string.Join(",", Enumerable.Range(1, 20000).Select(i => $$"""{"stream_id":{{i}},"name":"Canal número {{i}}","category_id":"1"}""")) + "]";
        var client = new XtreamClient(FakeHttp.Client(uri =>
            uri.Query.Contains("get_live_categories") ? FakeHttp.Json(Categories) : FakeHttp.Json(big), out _), Account);
        var reports = new List<CatalogProgress>();

        var catalog = await CatalogLoader.LoadAsync(client, null, new SyncProgress<CatalogProgress>(reports.Add));

        Assert.Equal(20000, catalog.Channels.Count);
        Assert.True(reports.Count >= 2, "progress reported while downloading");
        Assert.True(reports[^1].Bytes >= big.Length, "last report has the full size");
    }
}

/// <summary>IProgress that reports on the calling thread (Progress&lt;T&gt; posts to a sync context).</summary>
internal sealed class SyncProgress<T>(Action<T> report) : IProgress<T>
{
    public void Report(T value) => report(value);
}

public class ProfileTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "iptv-perfil-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void Favorites_toggle_in_order()
    {
        var p = new Profile();

        Assert.True(p.ToggleFavorite(5));
        Assert.True(p.ToggleFavorite(3));
        Assert.False(p.ToggleFavorite(5));
        Assert.True(p.ToggleFavorite(5));

        Assert.Equal([3L, 5], p.Favorites);
        Assert.True(p.IsFavorite(3));
        Assert.False(p.IsFavorite(9));
    }

    [Fact]
    public void Recents_keep_the_latest_first_without_repeats()
    {
        var p = new Profile();
        var t = DateTimeOffset.UnixEpoch;
        for (var i = 1; i <= Profile.MaxRecents + 5; i++) p.AddRecent(i, t.AddMinutes(i));
        p.AddRecent(10, t.AddDays(1));

        Assert.Equal(Profile.MaxRecents, p.Recents.Count);
        Assert.Equal(10L, p.Recents[0].Id);
        Assert.Equal(Profile.MaxRecents + 5, p.Recents[1].Id);
        Assert.Single(p.Recents, r => r.Id == 10);
    }

    [Fact]
    public void Saves_and_loads_back()
    {
        var store = new ProfileStore(Path.Combine(_dir, "perfil.json"));
        var p = new Profile { Volume = 35, Muted = true, LastCategoryId = "7" };
        p.ToggleFavorite(11);
        p.AddRecent(12, DateTimeOffset.UnixEpoch);
        p.Formats[13] = "m3u8";
        p.AudioTracks[14] = "Track 2 - [English]";

        store.Write(ProfileStore.Snapshot(p));
        var loaded = store.Load();

        Assert.Equal([11L], loaded.Favorites);
        Assert.Equal(12L, loaded.Recents.Single().Id);
        Assert.Equal("m3u8", loaded.Formats[13]);
        Assert.Equal("Track 2 - [English]", loaded.AudioTracks[14]);
        Assert.Equal((35, true, "7"), (loaded.Volume, loaded.Muted, loaded.LastCategoryId));
    }

    [Fact]
    public void Missing_or_broken_file_gives_a_fresh_profile()
    {
        var store = new ProfileStore(Path.Combine(_dir, "perfil.json"));
        Assert.Empty(store.Load().Favorites);

        Directory.CreateDirectory(_dir);
        File.WriteAllText(store.FilePath, "nada");
        Assert.Equal(80, store.Load().Volume);
    }

    [Fact]
    public void Account_folder_key_is_stable_and_ignores_the_password()
    {
        var a = AccountData.Key(new XtreamAccount("http://Srv.Test:8080", "joao", "senha1"));
        var b = AccountData.Key(new XtreamAccount("http://srv.test:8080", "joao", "outra"));
        var c = AccountData.Key(new XtreamAccount("http://srv.test:8080", "maria", "senha1"));

        Assert.Equal(16, a.Length);
        Assert.Equal(a, b);
        Assert.NotEqual(a, c);
    }
}

public class TrackLabelTests
{
    [Theory]
    [InlineData("Disable", "Desativado")]
    [InlineData("Track 1", "Faixa 1")]
    [InlineData("Track 2 - [English]", "Faixa 2 · Inglês")]
    [InlineData("Track 1 - [Portuguese]", "Faixa 1 · Português")]
    [InlineData("Track 3 - Dolby - [por]", "Faixa 3 · Dolby · Português")]
    [InlineData("Track 4 - [und]", "Faixa 4 · Idioma não informado")]
    [InlineData("Track 5 - [Klingon]", "Faixa 5 · Klingon")]
    [InlineData("", "Faixa sem nome")]
    [InlineData(null, "Faixa sem nome")]
    public void Translates_vlc_track_names(string? vlc, string expected)
    {
        Assert.Equal(expected, Display.TrackLabel(vlc));
    }
}

public class CatalogFingerprintTests
{
    private static Catalog Make(string name = "A", string? logo = null, long number = 1) => new(
        [new LiveCategory("1", "Abertos")],
        [new LiveChannel(10, name, number, "1", logo, null, false), new LiveChannel(11, "B", 2, "1", null, null, false)],
        DateTimeOffset.UnixEpoch);

    [Fact]
    public void Same_content_same_fingerprint_even_if_downloaded_later()
    {
        var a = Make();
        var b = new Catalog(a.Categories, a.Channels, DateTimeOffset.Now);

        Assert.Equal(a.Fingerprint, b.Fingerprint);
    }

    [Fact]
    public void Anything_shown_on_screen_changes_it()
    {
        var baseline = Make().Fingerprint;

        Assert.NotEqual(baseline, Make(name: "A2").Fingerprint);
        Assert.NotEqual(baseline, Make(logo: "http://img/a.png").Fingerprint);
        Assert.NotEqual(baseline, Make(number: 7).Fingerprint);
    }
}
