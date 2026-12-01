using IptvPlayer.Core.Xtream;

namespace IptvPlayer.Core.Library;

/// <summary>
/// Every live channel of the account, indexed by category, by id and for search. Built once per
/// download (or read from disk) and never changed afterwards, so any thread may read it.
/// </summary>
public sealed class Catalog
{
    /// <summary>Category id for channels whose category the panel did not list.</summary>
    public const string OrphanCategoryId = "__sem_categoria";

    private readonly Dictionary<string, List<LiveChannel>> _byCategory = new(StringComparer.Ordinal);
    private readonly Dictionary<long, LiveChannel> _byId = [];
    private readonly Dictionary<string, string> _categoryNames = new(StringComparer.Ordinal);
    private readonly NameIndex _names;

    public Catalog(IReadOnlyList<LiveCategory> categories, IReadOnlyList<LiveChannel> channels,
        DateTimeOffset fetchedAt, AccountInfo? account = null)
    {
        Categories = categories;
        Channels = channels;
        FetchedAt = fetchedAt;
        Account = account;

        foreach (var c in categories) _categoryNames.TryAdd(c.Id, c.Name);

        _names = new NameIndex(channels.Select(c => c.Name).ToList());
        var hasOrphans = false;
        for (var i = 0; i < channels.Count; i++)
        {
            var ch = channels[i];
            _byId.TryAdd(ch.StreamId, ch);

            var placed = false;
            foreach (var cat in ch.ExtraCategoryIds.Prepend(ch.CategoryId).Distinct())
            {
                if (!_categoryNames.ContainsKey(cat)) continue;
                AddTo(cat, ch);
                placed = true;
            }
            if (!placed)
            {
                AddTo(OrphanCategoryId, ch);
                hasOrphans = true;
            }
        }

        var visible = categories.Where(c => _byCategory.ContainsKey(c.Id)).ToList();
        if (hasOrphans)
        {
            _categoryNames[OrphanCategoryId] = "Sem categoria";
            visible.Add(new LiveCategory(OrphanCategoryId, "Sem categoria"));
        }
        VisibleCategories = visible;
        Fingerprint = ComputeFingerprint(categories, channels);
    }

    /// <summary>
    /// Changes whenever anything shown on screen changes (categories, names, numbers, logos, order).
    /// Lets the app skip rebuilding the lists when a fresh download brings the same catalog.
    /// </summary>
    public ulong Fingerprint { get; }

    public IReadOnlyList<LiveCategory> Categories { get; }
    public IReadOnlyList<LiveChannel> Channels { get; }
    public DateTimeOffset FetchedAt { get; }

    /// <summary>The subscription details known when the list was downloaded (null if never logged in).</summary>
    public AccountInfo? Account { get; }

    /// <summary>Categories that have at least one channel, in the panel's order.</summary>
    public IReadOnlyList<LiveCategory> VisibleCategories { get; }

    public IReadOnlyList<LiveChannel> InCategory(string categoryId) =>
        _byCategory.TryGetValue(categoryId, out var list) ? list : [];

    public int CountIn(string categoryId) => _byCategory.TryGetValue(categoryId, out var list) ? list.Count : 0;

    public LiveChannel? Find(long streamId) => _byId.GetValueOrDefault(streamId);

    public string? CategoryName(string categoryId) => _categoryNames.GetValueOrDefault(categoryId);

    /// <summary>
    /// Channels whose name contains every word typed, ignoring case and accents. Matches at the start
    /// of a word come first ("sp" finds "TV SP" before "Esportes"); ties keep the panel's order.
    /// </summary>
    public IReadOnlyList<LiveChannel> Search(string? query, int max = 1000) =>
        _names.Search(query, max).Select(i => Channels[i]).ToList();

    /// <summary>The same, leaving out channels that only sit in <paramref name="hidden"/> categories.</summary>
    public IReadOnlyList<LiveChannel> Search(string? query, int max, IReadOnlySet<string> hidden) =>
        hidden.Count == 0
            ? Search(query, max)
            : _names.Search(query, int.MaxValue).Select(i => Channels[i]).Where(c => IsShown(c, hidden)).Take(max).ToList();

    /// <summary>
    /// False when every category the channel sits in was hidden by the user. A channel in a hidden and in
    /// a visible category still shows up.
    /// </summary>
    public bool IsShown(LiveChannel channel, IReadOnlySet<string> hidden)
    {
        if (hidden.Count == 0) return true;
        var placed = false;
        foreach (var cat in channel.ExtraCategoryIds.Prepend(channel.CategoryId))
        {
            if (!_categoryNames.ContainsKey(cat) || cat == OrphanCategoryId) continue;
            if (!hidden.Contains(cat)) return true;
            placed = true;
        }
        return !placed && !hidden.Contains(OrphanCategoryId);
    }

    private static ulong ComputeFingerprint(IReadOnlyList<LiveCategory> categories, IReadOnlyList<LiveChannel> channels)
    {
        // FNV-1a over the fields that end up on screen.
        var hash = 14695981039346656037UL;
        void Mix(string? text)
        {
            foreach (var ch in text ?? "")
            {
                hash ^= ch;
                hash *= 1099511628211UL;
            }
            hash ^= 0x1F; // field separator
            hash *= 1099511628211UL;
        }
        foreach (var c in categories)
        {
            Mix(c.Id);
            Mix(c.Name);
        }
        foreach (var ch in channels)
        {
            Mix(ch.StreamId.ToString(System.Globalization.CultureInfo.InvariantCulture));
            Mix(ch.Name);
            Mix(ch.Number?.ToString(System.Globalization.CultureInfo.InvariantCulture));
            Mix(ch.CategoryId);
            foreach (var extra in ch.ExtraCategoryIds) Mix(extra);
            Mix(ch.LogoUrl);
        }
        return hash;
    }

    private void AddTo(string categoryId, LiveChannel channel)
    {
        if (!_byCategory.TryGetValue(categoryId, out var list))
        {
            list = [];
            _byCategory[categoryId] = list;
        }
        list.Add(channel);
    }
}
