using System.Text.Json;
using System.Text.Json.Serialization;
using IptvPlayer.Core.Xtream;

namespace IptvPlayer.Core.Vod;

/// <summary>
/// Keeps the last downloaded movie and series lists on disk (contas\&lt;código&gt;\filmes.json and
/// series.json), so the sections open with their posters right away and refresh in the background.
/// </summary>
public sealed class VodStore(string moviesPath, string seriesPath)
{
    private const int FormatVersion = 1;

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public string MoviesPath { get; } = moviesPath;
    public string SeriesPath { get; } = seriesPath;

    public Task SaveMoviesAsync(VodCatalog<Movie> catalog, CancellationToken ct = default) =>
        WriteAsync(MoviesPath, new MoviesFile(FormatVersion, catalog.FetchedAt, Categories(catalog.Categories),
            catalog.Items.Select(m => new MovieRow(m.StreamId, m.Name, m.CategoryId,
                m.ExtraCategoryIds.Count > 0 ? m.ExtraCategoryIds.ToList() : null,
                m.PosterUrl, m.Rating, m.Extension, m.Year, m.Added?.ToUnixTimeSeconds())).ToList()), ct);

    public Task SaveSeriesAsync(VodCatalog<Series> catalog, CancellationToken ct = default) =>
        WriteAsync(SeriesPath, new SeriesFile(FormatVersion, catalog.FetchedAt, Categories(catalog.Categories),
            catalog.Items.Select(s => new SeriesRow(s.SeriesId, s.Name, s.CategoryId,
                s.ExtraCategoryIds.Count > 0 ? s.ExtraCategoryIds.ToList() : null,
                s.PosterUrl, s.Rating, s.Year, s.Plot, s.Genre, s.Updated?.ToUnixTimeSeconds())).ToList()), ct);

    /// <summary>Null when there is no saved list or it cannot be read.</summary>
    public async Task<VodCatalog<Movie>?> LoadMoviesAsync(CancellationToken ct = default)
    {
        var file = await ReadAsync<MoviesFile>(MoviesPath, ct);
        if (file is null || file.V != FormatVersion) return null;
        var items = file.Items.Select(r => new Movie(r.Id, r.N, r.C, r.P, r.R, r.X, r.Y, Unix(r.A))
        {
            ExtraCategoryIds = r.Cs ?? [],
        }).ToList();
        return new VodCatalog<Movie>(Categories(file.Categories), items, file.FetchedAt);
    }

    public async Task<VodCatalog<Series>?> LoadSeriesAsync(CancellationToken ct = default)
    {
        var file = await ReadAsync<SeriesFile>(SeriesPath, ct);
        if (file is null || file.V != FormatVersion) return null;
        var items = file.Items.Select(r => new Series(r.Id, r.N, r.C, r.P, r.R, r.Y, r.Pl, r.G, Unix(r.U))
        {
            ExtraCategoryIds = r.Cs ?? [],
        }).ToList();
        return new VodCatalog<Series>(Categories(file.Categories), items, file.FetchedAt);
    }

    private static List<CategoryRow> Categories(IEnumerable<VodCategory> list) => list.Select(c => new CategoryRow(c.Id, c.Name)).ToList();

    private static List<VodCategory> Categories(IEnumerable<CategoryRow> list) => list.Select(c => new VodCategory(c.Id, c.Name)).ToList();

    private static DateTimeOffset? Unix(long? seconds) => seconds is > 0 ? DateTimeOffset.FromUnixTimeSeconds(seconds.Value) : null;

    private static async Task WriteAsync<TFile>(string path, TFile file, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        await using (var stream = File.Create(tmp))
        {
            await JsonSerializer.SerializeAsync(stream, file, Json, ct);
        }
        File.Move(tmp, path, overwrite: true);
    }

    private static async Task<TFile?> ReadAsync<TFile>(string path, CancellationToken ct) where TFile : class
    {
        if (!File.Exists(path)) return null;
        try
        {
            await using var stream = File.OpenRead(path);
            return await JsonSerializer.DeserializeAsync<TFile>(stream, Json, ct);
        }
        catch (Exception e) when (e is JsonException or IOException or NotSupportedException)
        {
            Log.Warn($"Não consegui ler {Path.GetFileName(path)}; vou baixar de novo", e);
            return null;
        }
    }

    private sealed record CategoryRow(string Id, string Name);

    private sealed record MoviesFile(int V, DateTimeOffset FetchedAt, List<CategoryRow> Categories, List<MovieRow> Items);

    private sealed record SeriesFile(int V, DateTimeOffset FetchedAt, List<CategoryRow> Categories, List<SeriesRow> Items);

    // Short property names: big accounts have tens of thousands of movies.
    private sealed record MovieRow(long Id, string N, string C, List<string>? Cs, string? P, double? R, string? X, int? Y, long? A);

    private sealed record SeriesRow(long Id, string N, string C, List<string>? Cs, string? P, double? R, int? Y, string? Pl, string? G, long? U);
}
