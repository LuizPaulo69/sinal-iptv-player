using System.Text;
using IptvPlayer.Core.Xtream;

namespace IptvPlayer.Core.Epg;

/// <summary>
/// Turns XMLTV channels and programmes into a guide file, keeping only the channels of the account's
/// list and a window of time around now. Descriptions go straight to a temporary file, so a big
/// guide never sits whole in memory.
/// </summary>
public sealed class GuideBuilder : IDisposable
{
    private const int MaxDescriptionChars = 2000;

    private readonly long _keepFrom;
    private readonly long _keepUntil;
    private readonly List<(string? Id, string? Name)> _catalog = [];
    private readonly HashSet<string> _catalogIds = new(StringComparer.Ordinal);
    private readonly HashSet<string> _xmltvIds = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string?> _xmltvIdByName = new(StringComparer.Ordinal); // null = ambiguous
    private readonly Dictionary<string, string> _idByName = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<TvGuide.Slot>> _slots = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _titleIndex = new(StringComparer.Ordinal);
    private readonly List<string> _titles = [];
    private readonly FileStream _descriptions;
    private HashSet<string>? _wanted;

    public GuideBuilder(string workDirectory, IEnumerable<LiveChannel> channels, DateTimeOffset now,
        TimeSpan keepPast, TimeSpan keepAhead)
    {
        _keepFrom = (now - keepPast).ToUnixTimeSeconds();
        _keepUntil = (now + keepAhead).ToUnixTimeSeconds();

        foreach (var ch in channels)
        {
            var id = TvGuide.IdKey(ch.EpgChannelId);
            if (id is not null) _catalogIds.Add(id);
            _catalog.Add((id, ChannelNames.Key(ch.Name)));
        }

        Directory.CreateDirectory(workDirectory);
        _descriptions = new FileStream(Path.Combine(workDirectory, $"descricoes-{Guid.NewGuid():N}.tmp"),
            FileMode.Create, FileAccess.ReadWrite, FileShare.None, 1 << 16, FileOptions.DeleteOnClose);
    }

    /// <summary>Programmes received.</summary>
    public int Read { get; private set; }

    /// <summary>Programmes of the account's channels inside the time window.</summary>
    public int Kept { get; private set; }

    public void AddChannel(XmltvChannel channel)
    {
        if (_wanted is not null) return; // channels come before programmes in XMLTV; late ones are ignored
        if (TvGuide.IdKey(channel.Id) is not { } id) return;
        _xmltvIds.Add(id);
        foreach (var name in channel.Names)
        {
            if (ChannelNames.Key(name) is not { } key) continue;
            if (_xmltvIdByName.TryGetValue(key, out var existing))
            {
                if (existing is not null && existing != id) _xmltvIdByName[key] = null;
            }
            else
            {
                _xmltvIdByName[key] = id;
            }
        }
    }

    public void AddProgramme(XmltvProgramme programme)
    {
        Read++;
        _wanted ??= DecideChannels();
        if (TvGuide.IdKey(programme.Channel) is not { } id || !_wanted.Contains(id)) return;

        var start = programme.Start.ToUnixTimeSeconds();
        var stop = programme.Stop?.ToUnixTimeSeconds() ?? 0;
        if (start >= _keepUntil) return;
        if (stop > start && stop <= _keepFrom) return;

        long descOffset = -1;
        var descLength = 0;
        if (programme.Description is { } desc && !string.IsNullOrWhiteSpace(desc))
        {
            desc = desc.Trim();
            if (desc.Length > MaxDescriptionChars)
            {
                var cut = char.IsHighSurrogate(desc[MaxDescriptionChars - 1]) ? MaxDescriptionChars - 1 : MaxDescriptionChars;
                desc = desc[..cut] + "…";
            }
            var bytes = Encoding.UTF8.GetBytes(desc);
            descOffset = _descriptions.Position;
            descLength = bytes.Length;
            _descriptions.Write(bytes);
        }

        if (!_slots.TryGetValue(id, out var list))
        {
            list = [];
            _slots[id] = list;
        }
        list.Add(new TvGuide.Slot(start, stop, TitleIndex(programme.Title), descOffset, descLength));
        Kept++;
    }

    /// <summary>Writes the guide file (atomically). Returns how many programmes it holds.</summary>
    public int Save(string path, DateTimeOffset fetchedAt)
    {
        _wanted ??= DecideChannels();

        var channels = new List<(string Id, TvGuide.Slot[] Slots)>();
        long coversUntil = 0;
        var count = 0;
        foreach (var (id, list) in _slots)
        {
            var slots = Tidy(list);
            if (slots.Length == 0) continue;
            channels.Add((id, slots));
            count += slots.Length;
            coversUntil = Math.Max(coversUntil, slots[^1].Stop);
        }
        var kept = channels.Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
        var names = _idByName.Where(kv => kept.Contains(kv.Value)).ToList();

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var tmp = path + ".tmp";
        using (var file = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
        {
            using (var writer = new BinaryWriter(file, Encoding.UTF8, leaveOpen: true))
            {
                writer.Write(Encoding.ASCII.GetBytes(TvGuide.Magic));
                writer.Write(fetchedAt.ToUnixTimeSeconds());
                writer.Write(coversUntil);
                writer.Write(count);

                writer.Write(_titles.Count);
                foreach (var title in _titles) writer.Write(title);

                writer.Write(names.Count);
                foreach (var (name, id) in names)
                {
                    writer.Write(name);
                    writer.Write(id);
                }

                writer.Write(channels.Count);
                foreach (var (id, slots) in channels)
                {
                    writer.Write(id);
                    writer.Write(slots.Length);
                    foreach (var s in slots)
                    {
                        writer.Write(s.Start);
                        writer.Write(s.Stop);
                        writer.Write(s.Title);
                        writer.Write(s.DescOffset);
                        writer.Write(s.DescLength);
                    }
                }

                writer.Write(_descriptions.Length);
            }
            _descriptions.Flush();
            _descriptions.Position = 0;
            _descriptions.CopyTo(file, 1 << 16);
        }
        File.Move(tmp, path, overwrite: true);
        return count;
    }

    public void Dispose() => _descriptions.Dispose();

    /// <summary>
    /// Which guide channels to keep: every epg id in the list, plus guide channels whose name matches a
    /// list channel whose id is missing from the guide. Decided once the guide's channel list is known.
    /// </summary>
    private HashSet<string> DecideChannels()
    {
        var wanted = new HashSet<string>(_catalogIds, StringComparer.Ordinal);
        if (_xmltvIds.Count == 0) return wanted;
        foreach (var (id, name) in _catalog)
        {
            if (id is not null && _xmltvIds.Contains(id)) continue;
            if (name is null || !_xmltvIdByName.TryGetValue(name, out var byName) || byName is null) continue;
            wanted.Add(byName);
            _idByName.TryAdd(name, byName);
        }
        return wanted;
    }

    private int TitleIndex(string title)
    {
        title = string.IsNullOrWhiteSpace(title) ? "Sem título" : title.Trim();
        if (_titleIndex.TryGetValue(title, out var index)) return index;
        index = _titles.Count;
        _titles.Add(title);
        _titleIndex[title] = index;
        return index;
    }

    /// <summary>Sorted, no repeats, no overlaps, every programme with an end, only inside the window.</summary>
    private TvGuide.Slot[] Tidy(List<TvGuide.Slot> list)
    {
        list.Sort(static (a, b) => a.Start.CompareTo(b.Start));
        var result = new List<TvGuide.Slot>(list.Count);
        for (var i = 0; i < list.Count; i++)
        {
            var slot = list[i];
            if (slot.Stop <= slot.Start)
            {
                long? nextStart = null;
                for (var j = i + 1; j < list.Count; j++)
                {
                    if (list[j].Start <= slot.Start) continue;
                    nextStart = list[j].Start;
                    break;
                }
                var stop = nextStart is { } n && n - slot.Start <= 12 * 3600 ? n : slot.Start + 3600;
                slot = slot with { Stop = stop };
            }
            if (result.Count > 0)
            {
                var previous = result[^1];
                if (slot.Start == previous.Start) continue;
                if (slot.Start < previous.Stop) result[^1] = previous with { Stop = slot.Start };
            }
            result.Add(slot);
        }
        return result.Where(s => s.Stop > _keepFrom && s.Start < _keepUntil && s.Stop > s.Start).ToArray();
    }
}
