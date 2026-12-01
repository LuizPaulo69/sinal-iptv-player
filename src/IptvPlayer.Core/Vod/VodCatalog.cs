using IptvPlayer.Core.Library;
using IptvPlayer.Core.Xtream;

namespace IptvPlayer.Core.Vod;

/// <summary>
/// Every movie (or every series) of the account, by category, by id and for search. Built once per
/// download (or read from disk) and never changed afterwards, so any thread may read it.
/// </summary>
public sealed class VodCatalog<T> where T : class, IVodItem
{
    /// <summary>Category id for items whose category the panel did not list.</summary>
    public const string OrphanCategoryId = "__sem_categoria";

    private readonly Dictionary<string, List<T>> _byCategory = new(StringComparer.Ordinal);
    private readonly Dictionary<long, T> _byId = [];
    private readonly Dictionary<string, string> _categoryNames = new(StringComparer.Ordinal);
    private readonly NameIndex _names;

    public VodCatalog(IReadOnlyList<VodCategory> categories, IReadOnlyList<T> items, DateTimeOffset fetchedAt)
    {
        Categories = categories;
        Items = items;
        FetchedAt = fetchedAt;
        foreach (var c in categories) _categoryNames.TryAdd(c.Id, c.Name);

        var hasOrphans = false;
        foreach (var item in items)
        {
            _byId.TryAdd(item.Id, item);
            var placed = false;
            foreach (var cat in item.ExtraCategoryIds.Prepend(item.CategoryId).Distinct())
            {
                if (!_categoryNames.ContainsKey(cat)) continue;
                AddTo(cat, item);
                placed = true;
            }
            if (!placed)
            {
                AddTo(OrphanCategoryId, item);
                hasOrphans = true;
            }
        }
        _names = new NameIndex(items.Select(i => i.Name).ToList());

        var visible = categories.Where(c => _byCategory.ContainsKey(c.Id)).ToList();
        if (hasOrphans)
        {
            _categoryNames[OrphanCategoryId] = "Sem categoria";
            visible.Add(new VodCategory(OrphanCategoryId, "Sem categoria"));
        }
        VisibleCategories = visible;
        Fingerprint = ComputeFingerprint(categories, items);
    }

    public static VodCatalog<T> Empty { get; } = new([], [], DateTimeOffset.MinValue);

    public IReadOnlyList<VodCategory> Categories { get; }
    public IReadOnlyList<T> Items { get; }
    public DateTimeOffset FetchedAt { get; }

    /// <summary>Changes whenever something shown on screen changes.</summary>
    public ulong Fingerprint { get; }

    /// <summary>Categories that have at least one item, in the panel's order.</summary>
    public IReadOnlyList<VodCategory> VisibleCategories { get; }

    public IReadOnlyList<T> InCategory(string categoryId) =>
        _byCategory.TryGetValue(categoryId, out var list) ? list : [];

    public int CountIn(string categoryId) => _byCategory.TryGetValue(categoryId, out var list) ? list.Count : 0;

    public T? Find(long id) => _byId.GetValueOrDefault(id);

    public string? CategoryName(string categoryId) => _categoryNames.GetValueOrDefault(categoryId);

    public IReadOnlyList<T> Search(string? query, int max = 500) =>
        _names.Search(query, max).Select(i => Items[i]).ToList();

    /// <summary>The same, leaving out titles that only sit in <paramref name="hidden"/> categories.</summary>
    public IReadOnlyList<T> Search(string? query, int max, IReadOnlySet<string> hidden) =>
        hidden.Count == 0
            ? Search(query, max)
            : _names.Search(query, int.MaxValue).Select(i => Items[i]).Where(item => IsShown(item, hidden)).Take(max).ToList();

    /// <summary>False when every category the title sits in was hidden by the user.</summary>
    public bool IsShown(T item, IReadOnlySet<string> hidden)
    {
        if (hidden.Count == 0) return true;
        var placed = false;
        foreach (var cat in item.ExtraCategoryIds.Prepend(item.CategoryId))
        {
            if (!_categoryNames.ContainsKey(cat) || cat == OrphanCategoryId) continue;
            if (!hidden.Contains(cat)) return true;
            placed = true;
        }
        return !placed && !hidden.Contains(OrphanCategoryId);
    }

    private void AddTo(string categoryId, T item)
    {
        if (!_byCategory.TryGetValue(categoryId, out var list))
        {
            list = [];
            _byCategory[categoryId] = list;
        }
        list.Add(item);
    }

    private static ulong ComputeFingerprint(IReadOnlyList<VodCategory> categories, IReadOnlyList<T> items)
    {
        var hash = 14695981039346656037UL;
        void Mix(string? text)
        {
            foreach (var ch in text ?? "")
            {
                hash ^= ch;
                hash *= 1099511628211UL;
            }
            hash ^= 0x1F;
            hash *= 1099511628211UL;
        }
        foreach (var c in categories)
        {
            Mix(c.Id);
            Mix(c.Name);
        }
        foreach (var item in items)
        {
            Mix(item.Id.ToString(System.Globalization.CultureInfo.InvariantCulture));
            Mix(item.Name);
            Mix(item.CategoryId);
            foreach (var extra in item.ExtraCategoryIds) Mix(extra);
            Mix(item.PosterUrl);
        }
        return hash;
    }
}
