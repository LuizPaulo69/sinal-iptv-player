using System.Text.Json;
using System.Text.Json.Serialization;
using IptvPlayer.Core.Xtream;

namespace IptvPlayer.Core.Library;

/// <summary>
/// Keeps the last downloaded catalog on disk, so the app opens with the channels already there
/// and refreshes them in the background.
/// </summary>
public sealed class CatalogStore(string filePath)
{
    private const int FormatVersion = 1;

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public string FilePath { get; } = filePath;

    public async Task SaveAsync(Catalog catalog, CancellationToken ct = default)
    {
        var file = new CatalogFile(
            FormatVersion,
            catalog.FetchedAt,
            catalog.Account is { } a
                ? new AccountFile(a.Status, a.ExpiresAt, a.IsTrial, a.MaxConnections, a.AllowedOutputFormats.ToList())
                : null,
            catalog.Categories.Select(c => new CategoryFile(c.Id, c.Name)).ToList(),
            catalog.Channels.Select(c => new ChannelFile(
                c.StreamId, c.Name, c.Number, c.CategoryId,
                c.ExtraCategoryIds.Count > 0 ? c.ExtraCategoryIds.ToList() : null,
                c.LogoUrl, c.EpgChannelId, c.HasArchive ? true : null)).ToList());

        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        var tmp = FilePath + ".tmp";
        await using (var stream = File.Create(tmp))
        {
            await JsonSerializer.SerializeAsync(stream, file, Json, ct);
        }
        File.Move(tmp, FilePath, overwrite: true);
    }

    /// <summary>Null when there is no saved catalog or it cannot be read.</summary>
    public async Task<Catalog?> LoadAsync(CancellationToken ct = default)
    {
        if (!File.Exists(FilePath)) return null;
        try
        {
            await using var stream = File.OpenRead(FilePath);
            var file = await JsonSerializer.DeserializeAsync<CatalogFile>(stream, Json, ct);
            if (file is null || file.V != FormatVersion) return null;

            var account = file.Account is { } a
                ? new AccountInfo(a.Status, a.ExpiresAt, a.IsTrial, a.MaxConnections, null, a.Formats ?? [])
                : null;
            var categories = file.Categories.Select(c => new LiveCategory(c.Id, c.Name)).ToList();
            var channels = file.Channels.Select(c => new LiveChannel(
                c.Id, c.N, c.Num, c.C, c.Logo, c.Epg, c.Arc == true)
            {
                ExtraCategoryIds = c.Cs ?? [],
            }).ToList();
            return new Catalog(categories, channels, file.FetchedAt, account);
        }
        catch (Exception e) when (e is JsonException or IOException or NotSupportedException)
        {
            Log.Warn("Não consegui ler a lista salva; vou baixar de novo", e);
            return null;
        }
    }

    private sealed record CatalogFile(
        int V,
        DateTimeOffset FetchedAt,
        AccountFile? Account,
        List<CategoryFile> Categories,
        List<ChannelFile> Channels);

    private sealed record AccountFile(string Status, DateTimeOffset? ExpiresAt, bool IsTrial, int? MaxConnections, List<string>? Formats);

    private sealed record CategoryFile(string Id, string Name);

    // Short property names: big accounts have tens of thousands of channels.
    private sealed record ChannelFile(long Id, string N, long? Num, string C, List<string>? Cs, string? Logo, string? Epg, bool? Arc);
}
