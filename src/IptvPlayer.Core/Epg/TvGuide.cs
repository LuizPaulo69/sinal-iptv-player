using System.Collections.Concurrent;
using System.Text;
using IptvPlayer.Core.Xtream;

namespace IptvPlayer.Core.Epg;

/// <summary>
/// The account's XMLTV guide, in memory as compact arrays: each title once, descriptions left in the
/// guide file until someone asks for one. Made by <see cref="GuideBuilder"/> and never changed
/// afterwards, so any thread may read it.
/// </summary>
public sealed class TvGuide
{
    internal const string Magic = "IPTVEPG1";
    private const int MaxCount = 50_000_000;

    internal readonly record struct Slot(long Start, long Stop, int Title, long DescOffset, int DescLength);

    private readonly Dictionary<string, Slot[]> _byId;
    private readonly Dictionary<string, string> _idByName;
    private readonly string[] _titles;
    private readonly long _descBase;
    private readonly ConcurrentDictionary<LiveChannel, Slot[]?> _resolved = new();

    private TvGuide(string filePath, DateTimeOffset fetchedAt, DateTimeOffset? coversUntil, int programmeCount,
        string[] titles, Dictionary<string, string> idByName, Dictionary<string, Slot[]> byId, long descBase)
    {
        FilePath = filePath;
        FetchedAt = fetchedAt;
        CoversUntil = coversUntil;
        ProgrammeCount = programmeCount;
        _titles = titles;
        _idByName = idByName;
        _byId = byId;
        _descBase = descBase;
    }

    /// <summary>The same guide read with another shift (shares everything, so it is cheap).</summary>
    private TvGuide(TvGuide source, TimeSpan shift)
        : this(source.FilePath, source.FetchedAt, source.CoversUntil, source.ProgrammeCount,
            source._titles, source._idByName, source._byId, source._descBase)
    {
        _resolved = source._resolved;
        Shift = shift;
    }

    public string FilePath { get; }
    public DateTimeOffset FetchedAt { get; }

    /// <summary>When the last programme in the guide ends (as the provider wrote it, without <see cref="Shift"/>).</summary>
    public DateTimeOffset? CoversUntil { get; }

    public int ChannelCount => _byId.Count;
    public int ProgrammeCount { get; }

    /// <summary>
    /// Added to every time of the guide. Some providers write the times in the wrong time zone, so the whole
    /// guide comes a few hours early or late; the user corrects it in Configurações.
    /// </summary>
    public TimeSpan Shift { get; }

    /// <summary>This guide with every time moved by <paramref name="shift"/> (not added to the current one).</summary>
    public TvGuide WithShift(TimeSpan shift) => shift == Shift ? this : new TvGuide(this, shift);

    /// <summary>
    /// Time to download it again: after 12 hours, or sooner when the guide is about to run out
    /// (but never within an hour of the last download, for providers that send very short guides).
    /// </summary>
    public bool IsStale(DateTimeOffset now)
    {
        var age = now - FetchedAt;
        if (age >= TimeSpan.FromHours(12) || age < TimeSpan.Zero) return true;
        return age >= TimeSpan.FromHours(1) && (CoversUntil is null || CoversUntil + Shift < now + TimeSpan.FromHours(2));
    }

    /// <summary>Whether the guide has this channel (by its epg id, or by name when the id does not match).</summary>
    public bool Covers(LiveChannel channel) => Resolve(channel) is not null;

    public (Programme? Now, Programme? Next) NowAndNext(LiveChannel channel, DateTimeOffset now)
    {
        if (Resolve(channel) is not { Length: > 0 } slots) return (null, null);
        var t = (now - Shift).ToUnixTimeSeconds();
        int lo = 0, hi = slots.Length - 1, found = -1;
        while (lo <= hi)
        {
            var mid = (lo + hi) >>> 1;
            if (slots[mid].Start <= t)
            {
                found = mid;
                lo = mid + 1;
            }
            else
            {
                hi = mid - 1;
            }
        }
        var current = found >= 0 && slots[found].Stop > t ? ToProgramme(slots[found]) : null;
        var next = found + 1 < slots.Length ? ToProgramme(slots[found + 1]) : null;
        return (current, next);
    }

    /// <summary>The programmes that overlap [from, to), in order.</summary>
    public IReadOnlyList<Programme> Between(LiveChannel channel, DateTimeOffset from, DateTimeOffset to)
    {
        if (Resolve(channel) is not { Length: > 0 } slots) return [];
        long a = (from - Shift).ToUnixTimeSeconds(), b = (to - Shift).ToUnixTimeSeconds();
        var list = new List<Programme>();
        foreach (var slot in slots)
        {
            if (slot.Start >= b) break;
            if (slot.Stop > a) list.Add(ToProgramme(slot));
        }
        return list;
    }

    internal async Task<string?> ReadDescriptionAsync(long offset, int length, CancellationToken ct)
    {
        try
        {
            await using var file = new FileStream(FilePath, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete, 4096, useAsync: true);
            file.Position = _descBase + offset;
            var bytes = new byte[length];
            await file.ReadExactlyAsync(bytes, ct);
            return Encoding.UTF8.GetString(bytes);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    internal static string? IdKey(string? epgId)
    {
        var s = epgId?.Trim();
        return string.IsNullOrEmpty(s) ? null : s.ToLowerInvariant();
    }

    private Slot[]? Resolve(LiveChannel channel) => _resolved.GetOrAdd(channel, ch =>
    {
        if (IdKey(ch.EpgChannelId) is { } id && _byId.TryGetValue(id, out var byId)) return byId;
        if (ChannelNames.Key(ch.Name) is { } name && _idByName.TryGetValue(name, out var mapped)
            && _byId.TryGetValue(mapped, out var byName))
        {
            return byName;
        }
        return null;
    });

    private Programme ToProgramme(Slot slot) => new(
        DateTimeOffset.FromUnixTimeSeconds(slot.Start) + Shift,
        DateTimeOffset.FromUnixTimeSeconds(slot.Stop) + Shift,
        _titles[slot.Title])
    {
        Source = this,
        DescriptionOffset = slot.DescOffset,
        DescriptionLength = slot.DescLength,
    };

    /// <summary>Reads a file written by <see cref="GuideBuilder.Save"/>. Throws when it is not one or is damaged.</summary>
    public static TvGuide Load(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete,
            1 << 16, FileOptions.SequentialScan);
        using var reader = new BinaryReader(file, Encoding.UTF8, leaveOpen: true);

        if (Encoding.ASCII.GetString(reader.ReadBytes(Magic.Length)) != Magic)
            throw new InvalidDataException("Não é um arquivo de guia.");

        var fetchedAt = DateTimeOffset.FromUnixTimeSeconds(reader.ReadInt64());
        var coversUntil = reader.ReadInt64();
        var programmeCount = Count(reader.ReadInt32());

        var titles = new string[Count(reader.ReadInt32())];
        for (var i = 0; i < titles.Length; i++) titles[i] = reader.ReadString();

        var nameCount = Count(reader.ReadInt32());
        var idByName = new Dictionary<string, string>(nameCount, StringComparer.Ordinal);
        for (var i = 0; i < nameCount; i++)
        {
            var name = reader.ReadString();
            idByName[name] = reader.ReadString();
        }

        var channelCount = Count(reader.ReadInt32());
        var byId = new Dictionary<string, Slot[]>(channelCount, StringComparer.Ordinal);
        for (var i = 0; i < channelCount; i++)
        {
            var id = reader.ReadString();
            var slots = new Slot[Count(reader.ReadInt32())];
            for (var j = 0; j < slots.Length; j++)
            {
                var slot = new Slot(reader.ReadInt64(), reader.ReadInt64(), reader.ReadInt32(), reader.ReadInt64(), reader.ReadInt32());
                if ((uint)slot.Title >= (uint)titles.Length) throw new InvalidDataException("Guia danificado.");
                slots[j] = slot;
            }
            byId[id] = slots;
        }

        var descLength = reader.ReadInt64();
        var descBase = file.Position;
        if (descLength < 0 || descBase + descLength != file.Length) throw new InvalidDataException("Guia cortado.");

        return new TvGuide(path, fetchedAt, coversUntil > 0 ? DateTimeOffset.FromUnixTimeSeconds(coversUntil) : null,
            programmeCount, titles, idByName, byId, descBase);
    }

    private static int Count(int n) =>
        n is < 0 or > MaxCount ? throw new InvalidDataException("Guia danificado.") : n;
}
