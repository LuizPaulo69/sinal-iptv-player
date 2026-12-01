using IptvPlayer.Core.Xtream;

namespace IptvPlayer.Core.Library;

/// <summary>Download progress: bytes of the full list, or categories done when going one by one.</summary>
public sealed record CatalogProgress(long Bytes, int CategoriesDone, int CategoriesTotal);

public static class CatalogLoader
{
    /// <summary>
    /// Downloads the whole live catalog: the categories plus every channel in one request. If the panel
    /// refuses, times out or sends nothing for the full list, it falls back to asking category by
    /// category, which every panel supports.
    /// </summary>
    public static async Task<Catalog> LoadAsync(XtreamClient client, AccountInfo? account,
        IProgress<CatalogProgress>? progress = null, CancellationToken ct = default)
    {
        var categoriesTask = client.GetLiveCategoriesAsync(ct);

        IReadOnlyList<LiveChannel>? channels = null;
        try
        {
            var bytes = progress is null ? null : new Progress<long>(b => progress.Report(new CatalogProgress(b, 0, 0)));
            channels = await client.GetAllLiveStreamsAsync(bytes, ct);
        }
        catch (XtreamException e) when (e.Kind is XtreamErrorKind.Timeout or XtreamErrorKind.ServerError or XtreamErrorKind.NotXtream)
        {
            Log.Warn("A lista completa de canais falhou; vou pedir categoria por categoria", e);
        }

        var categories = await categoriesTask;

        if (channels is null || (channels.Count == 0 && categories.Count > 0))
        {
            channels = await LoadByCategoryAsync(client, categories, progress, ct);
        }

        return new Catalog(categories, channels, DateTimeOffset.Now, account);
    }

    private static async Task<IReadOnlyList<LiveChannel>> LoadByCategoryAsync(XtreamClient client,
        IReadOnlyList<LiveCategory> categories, IProgress<CatalogProgress>? progress, CancellationToken ct)
    {
        var list = new List<LiveChannel>();
        var index = new Dictionary<long, int>();
        for (var i = 0; i < categories.Count; i++)
        {
            progress?.Report(new CatalogProgress(0, i, categories.Count));
            var category = categories[i];
            foreach (var ch in await client.GetLiveStreamsAsync(category.Id, ct))
            {
                if (index.TryGetValue(ch.StreamId, out var at))
                {
                    // Same channel listed in another category: remember that category too.
                    var known = list[at];
                    if (known.CategoryId != category.Id && !known.ExtraCategoryIds.Contains(category.Id))
                        list[at] = known with { ExtraCategoryIds = [.. known.ExtraCategoryIds, category.Id] };
                    continue;
                }
                index[ch.StreamId] = list.Count;
                list.Add(ch);
            }
        }
        progress?.Report(new CatalogProgress(0, categories.Count, categories.Count));
        return list;
    }
}
