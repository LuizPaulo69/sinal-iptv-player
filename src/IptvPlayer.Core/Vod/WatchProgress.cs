using System.Globalization;

namespace IptvPlayer.Core.Vod;

/// <summary>How far a movie or an episode was watched. Saved in the profile.</summary>
public sealed record WatchState
{
    public long PositionMs { get; init; }
    public long DurationMs { get; init; }
    public DateTimeOffset At { get; init; }

    /// <summary>Watched to the end (or into the credits).</summary>
    public bool Finished { get; init; }

    public string Title { get; init; } = "";
    public string? PosterUrl { get; init; }

    // Episodes only.
    public long? SeriesId { get; init; }
    public string? SeriesName { get; init; }
    public int? Season { get; init; }
    public int? Episode { get; init; }

    /// <summary>The last episode the series has: once it is watched, the series leaves "Continuar assistindo".</summary>
    public bool IsLastEpisode { get; init; }

    /// <summary>0 to 1.</summary>
    public double Fraction => DurationMs > 0 ? Math.Clamp((double)PositionMs / DurationMs, 0, 1) : 0;
}

public static class WatchRules
{
    /// <summary>Less than this is a peek: next time it starts from the beginning.</summary>
    public const long MinResumeMs = 60_000;

    /// <summary>Into the last 2 minutes (or the last 5%, for long ones) counts as watched: that is the credits.</summary>
    public static bool IsFinished(long positionMs, long durationMs) =>
        durationMs > 0 && positionMs >= durationMs - Math.Max(120_000, durationMs / 20);

    /// <summary>Where to start: the saved position, or null to start from the beginning.</summary>
    public static long? ResumeAt(WatchState? state) =>
        state is { Finished: false, PositionMs: >= MinResumeMs } ? state.PositionMs : null;

    public static string MovieKey(long movieId) => "f" + movieId.ToString(CultureInfo.InvariantCulture);

    public static string EpisodeKey(long episodeId) => "e" + episodeId.ToString(CultureInfo.InvariantCulture);
}

/// <summary>How times read on screen in the movie and series screens.</summary>
public static class VodText
{
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    /// <summary>"42:10" or "1:02:03".</summary>
    public static string Clock(long ms)
    {
        var t = TimeSpan.FromMilliseconds(Math.Max(0, ms));
        return t.TotalHours >= 1
            ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}"
            : $"{t.Minutes}:{t.Seconds:00}";
    }

    /// <summary>"1h 52min", "45 min", or null.</summary>
    public static string? Duration(int? seconds)
    {
        if (seconds is not > 0) return null;
        var minutes = (int)Math.Round(seconds.Value / 60.0);
        if (minutes < 60) return $"{Math.Max(1, minutes)} min";
        return minutes % 60 == 0 ? $"{minutes / 60}h" : $"{minutes / 60}h {minutes % 60:00}min";
    }

    /// <summary>"★ 7,3", or null.</summary>
    public static string? Rating(double? rating) =>
        rating is > 0 ? "★ " + rating.Value.ToString("0.0", PtBr) : null;

    /// <summary>"T2 · E5".</summary>
    public static string EpisodeCode(int season, int episode) => $"T{season} · E{episode}";
}
