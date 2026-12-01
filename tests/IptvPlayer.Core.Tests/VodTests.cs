using System.Net;
using System.Text.Json;
using IptvPlayer.Core.Library;
using IptvPlayer.Core.Vod;
using IptvPlayer.Core.Xtream;

namespace IptvPlayer.Core.Tests;

public class VodParserTests
{
    private static JsonDocument Doc(string json) => JsonDocument.Parse(json);

    [Fact]
    public void ReadsMoviesWithLooseFields()
    {
        using var doc = Doc("""
            [
              {"num":1,"name":"O Último Sinal (2021)","stream_type":"movie","stream_id":"20001","stream_icon":"http://img/1.jpg",
               "rating":"7.3","added":"1700000000","category_id":"5","container_extension":".MKV"},
              {"stream_id":20002,"name":"Noite em Planalto","rating_5based":4.1,"releaseDate":"2019-05-03","category_ids":[6,5],
               "container_extension":"mp4"},
              {"name":"sem id"},
              {"stream_id":20003,"name":"Estranho","container_extension":"m3u8?x=1","rating":""}
            ]
            """);
        var list = VodParser.Movies(doc, null);

        Assert.Equal(3, list.Count);
        var a = list[0];
        Assert.Equal((20001L, "5", "mkv", 7.3, 2021), (a.StreamId, a.CategoryId, a.Extension, a.Rating, a.Year));
        Assert.Equal("http://img/1.jpg", a.PosterUrl);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1700000000), a.Added);
        var b = list[1];
        Assert.Equal((8.2, 2019, "6"), (b.Rating, b.Year, b.CategoryId));
        Assert.Equal(["5"], b.ExtraCategoryIds);
        Assert.Null(list[2].Extension); // not a real extension
        Assert.Null(list[2].Rating);
    }

    [Fact]
    public void ReadsMovieDetailsWhereverThePanelPutsThem()
    {
        using var full = Doc("""
            {"info":{"name":"X","o_name":"The X","movie_image":"http://img/p.jpg","backdrop_path":["http://img/b1.jpg","http://img/b2.jpg"],
                     "plot":"Um filme.","genre":"Ação","director":"Fulana","cast":"A, B","releasedate":"2021-05-03",
                     "duration_secs":"6720","duration":"01:52:00","rating":"7,5","country":"Brasil","youtube_trailer":"dQw4w9WgXcQ"},
             "movie_data":{"stream_id":20001,"container_extension":"mkv"}}
            """);
        var d = VodParser.MovieInfo(full)!;
        Assert.Equal(("Um filme.", 6720, "mkv", 7.5), (d.Plot, d.DurationSeconds, d.Extension, d.Rating));
        Assert.Equal("http://img/b1.jpg", d.BackdropUrl);
        Assert.Equal("https://www.youtube.com/watch?v=dQw4w9WgXcQ", d.TrailerUrl);
        Assert.Equal("The X", d.OriginalName);

        using var odd = Doc("""
            {"info":{"description":"Outro.","duration":"52:00","backdrop_path":"http://img/b.jpg","container_extension":"mp4",
                     "youtube_trailer":"https://youtu.be/abc"},"movie_data":[]}
            """);
        var o = VodParser.MovieInfo(odd)!;
        Assert.Equal(("Outro.", 3120, "mp4", "http://img/b.jpg"), (o.Plot, o.DurationSeconds, o.Extension, o.BackdropUrl));
        Assert.Equal("https://youtu.be/abc", o.TrailerUrl);

        using var empty = Doc("""{"info":[],"movie_data":{"stream_id":1}}""");
        var e = VodParser.MovieInfo(empty)!;
        Assert.Null(e.Plot);
        Assert.Null(e.Extension);
    }

    [Fact]
    public void ReadsSeriesGroupedBySeason()
    {
        using var doc = Doc("""
            {"seasons":[{"season_number":1,"name":"Temporada 1","cover":"http://img/s1.jpg"},{"season_number":2,"name":"2"}],
             "info":{"name":"A Volta","plot":"Uma série.","genre":"Drama","backdrop_path":[],"rating":"8"},
             "episodes":{
               "2":[{"id":"402","episode_num":1,"title":"A Volta - S02E01 - Recomeço","container_extension":"mkv","season":2}],
               "1":[{"id":"302","episode_num":"2","title":"","container_extension":"mp4","info":{"duration_secs":2700,"plot":"Ep 2."}},
                    {"id":"301","episode_num":"1","title":"A Volta - S01E01","container_extension":"mp4","info":{"movie_image":"http://img/e1.jpg"}}]
             }}
            """);
        var s = VodParser.SeriesInfo(doc, "A Volta")!;

        Assert.Equal(("Uma série.", 8.0), (s.Plot, s.Rating));
        Assert.Equal([1, 2], s.Seasons.Select(x => x.Number));
        Assert.Equal(["Temporada 1", "Temporada 2"], s.Seasons.Select(x => x.Name));
        var first = s.Seasons[0].Episodes;
        Assert.Equal([301L, 302L], first.Select(e => e.Id));
        Assert.Equal(["Episódio 1", "Episódio 2"], first.Select(e => e.Title));
        Assert.Equal((2700, "Ep 2."), (first[1].DurationSeconds, first[1].Plot));
        Assert.Equal("http://img/e1.jpg", first[0].ImageUrl);
        Assert.Equal("Recomeço", s.Seasons[1].Episodes[0].Title);
        Assert.Equal("mkv", s.Seasons[1].Episodes[0].Extension);
    }

    [Fact]
    public void ReadsSeriesSentAsArrays()
    {
        using var perSeason = Doc("""{"info":{},"episodes":[[{"id":1,"title":"Piloto"}],[{"id":2,"title":"Volta"}]]}""");
        var a = VodParser.SeriesInfo(perSeason)!;
        Assert.Equal([(1, "Piloto"), (2, "Volta")], a.Seasons.Select(x => (x.Number, x.Episodes[0].Title)));

        using var flat = Doc("""{"info":{},"episodes":[{"id":5,"season":3,"episode_num":2,"title":"B"},{"id":4,"season":3,"episode_num":1,"title":"A"}]}""");
        var b = VodParser.SeriesInfo(flat)!;
        var season = Assert.Single(b.Seasons);
        Assert.Equal(3, season.Number);
        Assert.Equal(["A", "B"], season.Episodes.Select(e => e.Title));

        using var none = Doc("""{"info":{"name":"Vazia"},"episodes":[]}""");
        Assert.Empty(VodParser.SeriesInfo(none)!.Seasons);
    }

    [Theory]
    [InlineData("A Volta - S01E03 - O Retorno", "A Volta", 3, "O Retorno")]
    [InlineData("S1E3 Recomeço", null, 3, "Recomeço")]
    [InlineData("A Volta: Final", "A Volta", 9, "Final")]
    [InlineData("A Volta", "A Volta", 4, "Episódio 4")]
    [InlineData("Capítulo Único", "Outra", 1, "Capítulo Único")]
    public void CleansEpisodeTitles(string raw, string? series, int number, string expected) =>
        Assert.Equal(expected, VodParser.EpisodeTitle(raw, series, number));

    [Theory]
    [InlineData("01:52:00", 6720)]
    [InlineData("52:00", 3120)]
    [InlineData("112", null)]
    [InlineData("ab:cd", null)]
    public void ReadsDurations(string text, int? seconds) => Assert.Equal(seconds, VodParser.ParseDuration(text));
}

public class VodCatalogTests
{
    private static Movie M(long id, string name, string cat, params string[] extra) =>
        new(id, name, cat, null, null, "mp4", null, null) { ExtraCategoryIds = extra };

    private static readonly VodCatalog<Movie> Sample = new(
        [new VodCategory("1", "Ação"), new VodCategory("2", "Comédia"), new VodCategory("3", "Vazia")],
        [M(1, "O Último Sinal", "1"), M(2, "Noite em Planalto", "2", "1"), M(3, "Perdido", "99"), M(4, "Sinal Fechado", "2")],
        DateTimeOffset.Now);

    [Fact]
    public void GroupsByCategoryAndKeepsOrphans()
    {
        Assert.Equal(["Ação", "Comédia", "Sem categoria"], Sample.VisibleCategories.Select(c => c.Name));
        Assert.Equal([1L, 2L], Sample.InCategory("1").Select(m => m.StreamId));
        Assert.Equal(2, Sample.CountIn("2"));
        Assert.Equal("Perdido", Sample.InCategory(VodCatalog<Movie>.OrphanCategoryId).Single().Name);
        Assert.Equal("Noite em Planalto", Sample.Find(2)!.Name);
    }

    [Fact]
    public void SearchesNames()
    {
        // Both start a word with "sinal": the list order breaks the tie. "nal" is inside a word only.
        Assert.Equal(["O Último Sinal", "Sinal Fechado"], Sample.Search("sinal").Select(m => m.Name));
        Assert.Equal(["Noite em Planalto"], Sample.Search("planal").Select(m => m.Name));
    }
}

public class VodStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "iptv-vod-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (IOException) { }
    }

    [Fact]
    public async Task SavesAndReadsBothLists()
    {
        var store = new VodStore(Path.Combine(_dir, "filmes.json"), Path.Combine(_dir, "series.json"));
        var at = DateTimeOffset.Parse("2026-12-01T10:00:00-03:00");
        var movies = new VodCatalog<Movie>([new VodCategory("1", "Ação")],
            [new Movie(7, "Filme", "1", "http://p", 7.5, "mkv", 2021, at) { ExtraCategoryIds = ["2"] }], at);
        var series = new VodCatalog<Series>([new VodCategory("9", "Drama")],
            [new Series(8, "Série", "9", "http://c", 8, 2020, "Plot", "Drama", at)], at);

        await store.SaveMoviesAsync(movies);
        await store.SaveSeriesAsync(series);
        var m = (await store.LoadMoviesAsync())!;
        var s = (await store.LoadSeriesAsync())!;

        Assert.Equal(movies.Items[0], m.Items[0] with { ExtraCategoryIds = movies.Items[0].ExtraCategoryIds });
        Assert.Equal(["2"], m.Items[0].ExtraCategoryIds);
        Assert.Equal(movies.Fingerprint, m.Fingerprint);
        Assert.Equal(series.Items[0], s.Items[0] with { ExtraCategoryIds = series.Items[0].ExtraCategoryIds });
        Assert.Equal(at, m.FetchedAt);
    }

    [Fact]
    public async Task IgnoresAMissingOrBrokenFile()
    {
        var store = new VodStore(Path.Combine(_dir, "filmes.json"), Path.Combine(_dir, "series.json"));
        Assert.Null(await store.LoadMoviesAsync());
        Directory.CreateDirectory(_dir);
        await File.WriteAllTextAsync(store.SeriesPath, "{ quebrado");
        Assert.Null(await store.LoadSeriesAsync());
    }
}

public class WatchProgressTests
{
    private static readonly DateTimeOffset T = DateTimeOffset.Parse("2026-12-01T20:00:00Z");

    [Theory]
    [InlineData(0, 6_000_000, false)]
    [InlineData(5_600_000, 6_000_000, false)]
    [InlineData(5_700_000, 6_000_000, true)]   // the last 5% of a 100-minute movie
    [InlineData(2_590_000, 2_700_000, true)]   // the last 2 minutes of a 45-minute episode
    [InlineData(1_000, 0, false)]              // unknown length
    public void KnowsWhenSomethingWasWatched(long position, long duration, bool finished) =>
        Assert.Equal(finished, WatchRules.IsFinished(position, duration));

    [Fact]
    public void ResumesOnlyFromAMeaningfulSpot()
    {
        Assert.Null(WatchRules.ResumeAt(null));
        Assert.Null(WatchRules.ResumeAt(new WatchState { PositionMs = 30_000, DurationMs = 6_000_000 }));
        Assert.Null(WatchRules.ResumeAt(new WatchState { PositionMs = 3_000_000, DurationMs = 6_000_000, Finished = true }));
        Assert.Equal(3_000_000, WatchRules.ResumeAt(new WatchState { PositionMs = 3_000_000, DurationMs = 6_000_000 }));
    }

    [Fact]
    public void ListsWhatWasLeftHalfwayOncePerSeries()
    {
        var p = new Profile();
        p.SetProgress("f1", new WatchState { Title = "Filme velho", PositionMs = 600_000, DurationMs = 6_000_000, At = T.AddDays(-3) });
        p.SetProgress("f2", new WatchState { Title = "Filme visto", PositionMs = 5_990_000, DurationMs = 6_000_000, At = T, Finished = true });
        p.SetProgress("f3", new WatchState { Title = "Espiada", PositionMs = 20_000, DurationMs = 6_000_000, At = T });
        p.SetProgress("e10", new WatchState { Title = "S1E1", SeriesId = 5, PositionMs = 900_000, DurationMs = 2_700_000, At = T.AddHours(-2) });
        p.SetProgress("e11", new WatchState { Title = "S1E2", SeriesId = 5, PositionMs = 600_000, DurationMs = 2_700_000, At = T.AddHours(-1) });

        Assert.Equal(["S1E2", "Filme velho"], p.ContinueWatching().Select(x => x.State.Title));
    }

    [Fact]
    public void KeepsASeriesGoingBetweenEpisodes()
    {
        var p = new Profile();
        // Finished E1, the next one started by itself and was left after 3 seconds.
        p.SetProgress("e10", new WatchState { Title = "A1", SeriesId = 5, PositionMs = 2_700_000, DurationMs = 2_700_000, Finished = true, At = T.AddHours(-2) });
        p.SetProgress("e11", new WatchState { Title = "A2", SeriesId = 5, PositionMs = 3_000, DurationMs = 2_700_000, At = T.AddHours(-1) });
        // Only a peek: not "being watched".
        p.SetProgress("e20", new WatchState { Title = "B1", SeriesId = 6, PositionMs = 20_000, DurationMs = 2_700_000, At = T });
        // The last episode, watched to the end: the series is done.
        p.SetProgress("e30", new WatchState { Title = "C9", SeriesId = 7, PositionMs = 2_700_000, DurationMs = 2_700_000, Finished = true, IsLastEpisode = true, At = T });
        // An episode watched to the end with more to come.
        p.SetProgress("e40", new WatchState { Title = "D3", SeriesId = 8, PositionMs = 2_700_000, DurationMs = 2_700_000, Finished = true, At = T.AddMinutes(-5) });

        Assert.Equal(["D3", "A2"], p.ContinueWatching().Select(x => x.State.Title));
    }

    [Fact]
    public void KeepsTheProfileSmall()
    {
        var p = new Profile();
        for (var i = 0; i < Profile.MaxWatching + 10; i++)
            p.SetProgress("f" + i, new WatchState { PositionMs = 90_000, At = T.AddMinutes(i) });
        Assert.Equal(Profile.MaxWatching, p.Watching.Count);
        Assert.False(p.Watching.ContainsKey("f0")); // the oldest went first
    }

    [Fact]
    public void OldProfilesStillLoad()
    {
        var dir = Path.Combine(Path.GetTempPath(), "iptv-perfil-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var store = new ProfileStore(Path.Combine(dir, "perfil.json"));
            File.WriteAllText(store.FilePath, """{"favorites":[3],"volume":40}""");
            var old = store.Load();
            Assert.Equal([3L], old.Favorites);
            Assert.Empty(old.Watching);
            Assert.Empty(old.FavoriteMovies);

            old.FavoriteMovies.Add(9);
            old.SetProgress("e7", new WatchState { Title = "Ep", PositionMs = 120_000, DurationMs = 2_700_000, SeriesId = 2, Season = 1, Episode = 3, At = T });
            store.Write(ProfileStore.Snapshot(old));
            var back = store.Load();
            Assert.Equal([9L], back.FavoriteMovies);
            Assert.Equal((120_000L, 2L, 3), (back.Watching["e7"].PositionMs, back.Watching["e7"].SeriesId!.Value, back.Watching["e7"].Episode!.Value));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Theory]
    [InlineData(42_000, "0:42")]
    [InlineData(2_530_000, "42:10")]
    [InlineData(3_723_000, "1:02:03")]
    public void WritesClocks(long ms, string text) => Assert.Equal(text, VodText.Clock(ms));

    [Theory]
    [InlineData(6720, "1h 52min")]
    [InlineData(2700, "45 min")]
    [InlineData(7200, "2h")]
    [InlineData(null, null)]
    public void WritesDurations(int? seconds, string? text) => Assert.Equal(text, VodText.Duration(seconds));

    [Fact]
    public void WritesRatingsTheBrazilianWay() => Assert.Equal("★ 7,3", VodText.Rating(7.3));
}

public class VodClientTests
{
    [Fact]
    public void BuildsPlayableAddresses()
    {
        var client = new XtreamClient(new HttpClient(), new XtreamAccount("http://srv:8080", "u s", "p&w"));
        Assert.Equal("http://srv:8080/movie/u%20s/p%26w/20001.mkv",
            client.MovieUrl(new Movie(20001, "X", "1", null, null, "mkv", null, null)));
        Assert.Equal("http://srv:8080/movie/u%20s/p%26w/20002.mp4",
            client.MovieUrl(new Movie(20002, "Y", "1", null, null, null, null, null)));
        Assert.Equal("http://srv:8080/series/u%20s/p%26w/401.mkv",
            client.EpisodeUrl(new Episode(401, 1, 1, "E", "mkv", null, null, null, null)));
    }

    [Fact]
    public async Task AsksForDetailsById()
    {
        using var http = FakeHttp.Client(uri => FakeHttp.Json(uri.Query.Contains("get_vod_info")
            ? """{"info":{"plot":"P"},"movie_data":{"container_extension":"mkv"}}"""
            : """{"info":{"name":"S"},"episodes":{"1":[{"id":9,"episode_num":1,"title":"S - S01E01 - Piloto"}]}}"""), out var handler);
        var client = new XtreamClient(http, new XtreamAccount("http://srv", "u", "p"));

        Assert.Equal("P", (await client.GetMovieDetailsAsync(20001))!.Plot);
        Assert.Equal("Piloto", (await client.GetSeriesDetailsAsync(30001, "S"))!.Seasons[0].Episodes[0].Title);
        Assert.Contains("action=get_vod_info&vod_id=20001", handler.Requests[0].Query);
        Assert.Contains("action=get_series_info&series_id=30001", handler.Requests[1].Query);
    }

    [Fact]
    public async Task FallsBackToOneCategoryAtATime()
    {
        using var http = FakeHttp.Client(uri =>
        {
            var q = uri.Query;
            if (q.Contains("get_vod_categories")) return FakeHttp.Json("""[{"category_id":"1","category_name":"A"},{"category_id":"2","category_name":"B"}]""");
            if (q.Contains("category_id=1")) return FakeHttp.Json("""[{"stream_id":1,"name":"Um"},{"stream_id":2,"name":"Dois"}]""");
            if (q.Contains("category_id=2")) return FakeHttp.Json("""[{"stream_id":2,"name":"Dois"}]""");
            return FakeHttp.Status(HttpStatusCode.InternalServerError); // the full list fails
        }, out _);
        var client = new XtreamClient(http, new XtreamAccount("http://srv", "u", "p"));

        var catalog = await VodLoader.LoadMoviesAsync(client);

        Assert.Equal([1L, 2L], catalog.Items.Select(m => m.StreamId));
        Assert.Equal(["2"], catalog.Find(2)!.ExtraCategoryIds);
        Assert.Equal(2, catalog.CountIn("1"));
    }
}
