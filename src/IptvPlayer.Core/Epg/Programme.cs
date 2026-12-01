using System.Globalization;

namespace IptvPlayer.Core.Epg;

/// <summary>One programme in a channel's guide. Times are absolute; the app shows them in the PC's time zone.</summary>
public sealed record Programme(DateTimeOffset Start, DateTimeOffset Stop, string Title)
{
    /// <summary>
    /// Known up front when the programme came from the panel's API. Programmes from the XMLTV guide
    /// leave it in the guide file: use <see cref="GetDescriptionAsync"/>.
    /// </summary>
    public string? Description { get; init; }

    internal TvGuide? Source { get; init; }
    internal long DescriptionOffset { get; init; } = -1;
    internal int DescriptionLength { get; init; }

    public bool IsOn(DateTimeOffset now) => Start <= now && now < Stop;

    /// <summary>How much of it has aired, from 0 to 1.</summary>
    public double Progress(DateTimeOffset now)
    {
        var total = (Stop - Start).TotalSeconds;
        if (total <= 0) return 0;
        return Math.Clamp((now - Start).TotalSeconds / total, 0, 1);
    }

    public TimeSpan Remaining(DateTimeOffset now) => Stop > now ? Stop - now : TimeSpan.Zero;

    public Task<string?> GetDescriptionAsync(CancellationToken ct = default)
    {
        if (Description is not null) return Task.FromResult<string?>(Description.Length == 0 ? null : Description);
        if (Source is null || DescriptionOffset < 0 || DescriptionLength <= 0) return Task.FromResult<string?>(null);
        return Source.ReadDescriptionAsync(DescriptionOffset, DescriptionLength, ct);
    }
}

/// <summary>Lookups on a channel's programme list (sorted by start, no overlaps).</summary>
public static class Schedule
{
    /// <summary>The same programmes with every time moved by <paramref name="by"/> (see <see cref="TvGuide.Shift"/>).</summary>
    public static IReadOnlyList<Programme> Shifted(IReadOnlyList<Programme> programmes, TimeSpan by) =>
        by == TimeSpan.Zero || programmes.Count == 0
            ? programmes
            : programmes.Select(p => p with { Start = p.Start + by, Stop = p.Stop + by }).ToList();

    /// <summary>What is on at <paramref name="now"/> and what comes after. Either can be null: guides have gaps.</summary>
    public static (Programme? Now, Programme? Next) NowAndNext(IReadOnlyList<Programme> programmes, DateTimeOffset now)
    {
        int lo = 0, hi = programmes.Count - 1, found = -1;
        while (lo <= hi)
        {
            var mid = (lo + hi) >>> 1;
            if (programmes[mid].Start <= now)
            {
                found = mid;
                lo = mid + 1;
            }
            else
            {
                hi = mid - 1;
            }
        }

        var current = found >= 0 && programmes[found].Stop > now ? programmes[found] : null;
        var next = found + 1 < programmes.Count ? programmes[found + 1] : null;
        return (current, next);
    }
}

/// <summary>How guide times read on screen, in Brazilian Portuguese.</summary>
public static class EpgText
{
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    public static string Clock(DateTimeOffset time, TimeZoneInfo? zone = null) =>
        TimeZoneInfo.ConvertTime(time, zone ?? TimeZoneInfo.Local).ToString("HH:mm", CultureInfo.InvariantCulture);

    /// <summary>"19:30 – 21:30".</summary>
    public static string Range(Programme programme, TimeZoneInfo? zone = null) =>
        $"{Clock(programme.Start, zone)} – {Clock(programme.Stop, zone)}";

    /// <summary>"faltam 48 min", "faltam 1h10", "faltam 2h", "termina agora".</summary>
    public static string Remaining(TimeSpan left)
    {
        var minutes = (int)Math.Ceiling(left.TotalMinutes);
        if (minutes <= 1) return "termina agora";
        if (minutes < 60) return $"faltam {minutes} min";
        var hours = minutes / 60;
        var rest = minutes % 60;
        return rest == 0 ? $"faltam {hours}h" : $"faltam {hours}h{rest:00}";
    }

    /// <summary>"Hoje", "Amanhã", "Ontem" or "dom., 29/11".</summary>
    public static string Day(DateOnly day, DateOnly today)
    {
        if (day == today) return "Hoje";
        if (day == today.AddDays(1)) return "Amanhã";
        if (day == today.AddDays(-1)) return "Ontem";
        return day.ToString("ddd, dd/MM", PtBr);
    }

    public static DateOnly LocalDay(DateTimeOffset time, TimeZoneInfo? zone = null) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(time, zone ?? TimeZoneInfo.Local).DateTime);

    /// <summary>The guide time correction as read on screen: "Sem ajuste", "+1 h", "−2 h 30 min", "+30 min".</summary>
    public static string Shift(int minutes)
    {
        if (minutes == 0) return "Sem ajuste";
        var sign = minutes > 0 ? "+" : "−";
        var abs = Math.Abs(minutes);
        int h = abs / 60, m = abs % 60;
        var text = h == 0 ? $"{m} min" : m == 0 ? $"{h} h" : $"{h} h {m} min";
        return sign + text;
    }
}

/// <summary>A guide problem the user can read ("O provedor não mandou o guia de programação.").</summary>
public sealed class EpgException(string message, Exception? inner = null) : Exception(message, inner);
