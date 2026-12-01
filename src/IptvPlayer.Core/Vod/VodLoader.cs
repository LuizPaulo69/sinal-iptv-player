using IptvPlayer.Core.Library;
using IptvPlayer.Core.Xtream;

namespace IptvPlayer.Core.Vod;

/// <summary>
/// Downloads the movie or series catalog: the categories plus every item in one request. If the panel
/// refuses, times out or sends nothing for the full list, it asks category by category.
/// </summary>
public static class VodLoader
{
    public static Task<VodCatalog<Movie>> LoadMoviesAsync(XtreamClient client,
        IProgress<CatalogProgress>? progress = null, CancellationToken ct = default) =>
        LoadAsync("filmes", client.GetMovieCategoriesAsync, client.GetAllMoviesAsync, client.GetMoviesAsync,
            (m, extra) => m with { ExtraCategoryIds = extra }, progress, ct);

    public static Task<VodCatalog<Series>> LoadSeriesAsync(XtreamClient client,
        IProgress<CatalogProgress>? progress = null, CancellationToken ct = default) =>
        LoadAsync("séries", client.GetSeriesCategoriesAsync, client.GetAllSeriesAsync, client.GetSeriesAsync,
            (s, extra) => s with { ExtraCategoryIds = extra }, progress, ct);

    private static async Task<VodCatalog<T>> LoadAsync<T>(
        string what,
        Func<CancellationToken, Task<IReadOnlyList<VodCategory>>> categoriesOf,
        Func<IProgress<long>?, CancellationToken, Task<IReadOnlyList<T>>> all,
        Func<string, CancellationToken, Task<IReadOnlyList<T>>> inCategory,
        Func<T, IReadOnlyList<string>, T> withExtra,
        IProgress<CatalogProgress>? progress,
        CancellationToken ct) where T : class, IVodItem
    {
        var categoriesTask = categoriesOf(ct);

        IReadOnlyList<T>? items = null;
        try
        {
            var bytes = progress is null ? null : new Progress<long>(b => progress.Report(new CatalogProgress(b, 0, 0)));
            items = await all(bytes, ct);
        }
        catch (XtreamException e) when (e.Kind is XtreamErrorKind.Timeout or XtreamErrorKind.ServerError or XtreamErrorKind.NotXtream)
        {
            Log.Warn($"A lista completa de {what} falhou; vou pedir categoria por categoria", e);
        }

        var categories = await categoriesTask;
        if (items is null || (items.Count == 0 && categories.Count > 0))
        {
            var list = new List<T>();
            var index = new Dictionary<long, int>();
            for (var i = 0; i < categories.Count; i++)
            {
                progress?.Report(new CatalogProgress(0, i, categories.Count));
                var category = categories[i];
                foreach (var item in await inCategory(category.Id, ct))
                {
                    if (index.TryGetValue(item.Id, out var at))
                    {
                        var known = list[at];
                        if (known.CategoryId != category.Id && !known.ExtraCategoryIds.Contains(category.Id))
                            list[at] = withExtra(known, [.. known.ExtraCategoryIds, category.Id]);
                        continue;
                    }
                    index[item.Id] = list.Count;
                    list.Add(item);
                }
            }
            progress?.Report(new CatalogProgress(0, categories.Count, categories.Count));
            items = list;
        }

        return new VodCatalog<T>(categories, items, DateTimeOffset.Now);
    }
}
