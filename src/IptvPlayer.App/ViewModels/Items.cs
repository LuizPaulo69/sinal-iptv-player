using CommunityToolkit.Mvvm.ComponentModel;
using IptvPlayer.Core.Epg;
using IptvPlayer.Core.Xtream;

namespace IptvPlayer.App.ViewModels;

/// <summary>A row of the category list: a real category, or one of the app's own (favorites, recents).</summary>
public sealed partial class CategoryItem(string id, string name, string? glyph = null, string? section = null) : ObservableObject
{
    public const string FavoritesId = "__favoritos";
    public const string RecentsId = "__recentes";
    public const string ContinueId = "__continuar";

    public string Id { get; } = id;
    public string Name { get; } = name;

    /// <summary>Icon (Segoe Fluent Icons) for the app's own lists; null for the provider's categories.</summary>
    public string? Glyph { get; } = glyph;

    public bool IsSpecial => Glyph is not null;

    /// <summary>The heading the category sits under in the side list.</summary>
    public string Section { get; } = section ?? (glyph is not null ? "AO VIVO" : "CATEGORIAS");

    [ObservableProperty]
    private int _count;
}

/// <summary>A channel row. One instance per channel, shared by every list it shows up in.</summary>
public sealed partial class ChannelItem(LiveChannel channel, string? categoryName) : ObservableObject
{
    public LiveChannel Channel { get; } = channel;
    public string Name => Channel.Name;
    public string NumberText => Channel.Number?.ToString() ?? "";
    public string? CategoryName { get; } = categoryName;
    public string? LogoUrl => Channel.LogoUrl;

    /// <summary>Shown where the logo would be when the channel has none (or it does not load).</summary>
    public string Initials { get; } = MakeInitials(channel.Name);

    /// <summary>This is the channel on the player (it stays marked after an error or a stop).</summary>
    [ObservableProperty]
    private bool _isPlaying;

    /// <summary>And it is on air right now.</summary>
    [ObservableProperty]
    private bool _isLive;

    [ObservableProperty]
    private bool _isFavorite;

    // From the programme guide (all empty when the guide does not have the channel).
    [ObservableProperty]
    private bool _hasGuide;

    [ObservableProperty]
    private string? _nowTitle;

    /// <summary>0 to 1, in steps of 1%, so the 30 s refresh does not touch every row each time.</summary>
    [ObservableProperty]
    private double _nowProgress;

    [ObservableProperty]
    private string? _nowLeft;

    /// <summary>"21:30 Mesa Redonda".</summary>
    [ObservableProperty]
    private string? _nextText;

    public void SetGuide(Programme? now, Programme? next, DateTimeOffset at)
    {
        HasGuide = now is not null || next is not null;
        NowTitle = now?.Title;
        NowProgress = now is null ? 0 : Math.Round(now.Progress(at), 2);
        NowLeft = now is null ? null : EpgText.Remaining(now.Remaining(at));
        NextText = next is null ? null : $"{EpgText.Clock(next.Start)} {next.Title}";
    }

    private static string MakeInitials(string name)
    {
        var words = name.Split([' ', '-', ':', '|', '.', '[', ']', '(', ')'], StringSplitOptions.RemoveEmptyEntries)
            .Where(w => char.IsLetterOrDigit(w[0]))
            .Take(2)
            .Select(w => char.ToUpperInvariant(w[0]));
        var text = string.Concat(words);
        return text.Length == 0 ? "TV" : text;
    }
}

/// <summary>An audio or subtitle track as offered in the menus.</summary>
public sealed record TrackChoice(int Id, string Label, string RawName, bool IsCurrent);

/// <summary>A line of the schedule of the channel on the player: a day header or a programme.</summary>
public sealed partial class ScheduleRow : ObservableObject
{
    private ScheduleRow(string? dayLabel, DateOnly? day, Programme? programme)
    {
        DayLabel = dayLabel;
        Day = day;
        Programme = programme;
    }

    public static ScheduleRow ForDay(string label, DateOnly day) => new(label, day, null);

    public static ScheduleRow ForProgramme(Programme programme, DateTimeOffset now)
    {
        var row = new ScheduleRow(null, null, programme);
        row.Refresh(now);
        return row;
    }

    public bool IsDay => DayLabel is not null;
    public string? DayLabel { get; }
    public DateOnly? Day { get; }
    public Programme? Programme { get; }
    public string Time => Programme is null ? "" : EpgText.Clock(Programme.Start);
    public string Title => Programme?.Title ?? "";

    [ObservableProperty]
    private bool _isNow;

    [ObservableProperty]
    private bool _isPast;

    public void Refresh(DateTimeOffset now)
    {
        if (Programme is null) return;
        IsNow = Programme.IsOn(now);
        IsPast = Programme.Stop <= now;
    }
}
