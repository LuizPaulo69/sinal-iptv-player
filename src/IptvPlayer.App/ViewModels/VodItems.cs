using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using IptvPlayer.Core.Vod;
using IptvPlayer.Core.Xtream;

namespace IptvPlayer.App.ViewModels;

public enum AppSection
{
    Live,
    Movies,
    Series,
}

/// <summary>A poster in the movie or series grid.</summary>
public sealed partial class PosterItem : ObservableObject
{
    public PosterItem(IVodItem item, string? subtitle)
    {
        Item = item;
        Subtitle = subtitle;
        Initials = MakeInitials(item.Name);
    }

    public IVodItem Item { get; }
    public long Id => Item.Id;
    public bool IsSeries => Item is Series;
    public string Title => Item.Name;
    public string? Subtitle { get; }
    public string? PosterUrl => Item.PosterUrl;

    /// <summary>Shown on the poster while the picture is missing.</summary>
    public string Initials { get; }

    /// <summary>"Continuar assistindo": the episode it stopped at ("T2 · E5").</summary>
    public string? Badge { get; init; }

    /// <summary>The episode to continue, for series in "Continuar assistindo".</summary>
    public long? EpisodeId { get; init; }

    /// <summary>How much was watched, 0 to 1 (0 hides the bar).</summary>
    [ObservableProperty]
    private double _progress;

    [ObservableProperty]
    private bool _isFavorite;

    private static string MakeInitials(string name)
    {
        var words = name.Split([' ', '-', ':', '(', ')'], StringSplitOptions.RemoveEmptyEntries)
            .Where(w => char.IsLetterOrDigit(w[0]) && w.Length > 2)
            .Take(2)
            .Select(w => char.ToUpperInvariant(w[0]));
        var text = string.Concat(words);
        return text.Length == 0 ? "?" : text;
    }
}

/// <summary>A row of posters. The grid is a list of rows, so only the rows on screen are built.</summary>
public sealed record PosterRow(IReadOnlyList<PosterItem> Items);

public sealed partial class SeasonItem(Season season) : ObservableObject
{
    public Season Season { get; } = season;
    public string Name => Season.Name;

    [ObservableProperty]
    private bool _isSelected;
}

public sealed partial class EpisodeItem(Episode episode, string? fallbackImage) : ObservableObject
{
    public Episode Episode { get; } = episode;
    public string Number => Episode.Number.ToString(System.Globalization.CultureInfo.InvariantCulture);
    public string Title => Episode.Title;
    public string? Duration => VodText.Duration(Episode.DurationSeconds);
    public string? Plot => Episode.Plot;
    public string? ImageUrl => Episode.ImageUrl ?? fallbackImage;

    [ObservableProperty]
    private double _progress;

    [ObservableProperty]
    private bool _isWatched;

    /// <summary>The episode "Assistir" would play: the one in progress, or the first not watched.</summary>
    [ObservableProperty]
    private bool _isNext;
}

/// <summary>The page of a movie or a series. Filled in as the panel answers.</summary>
public sealed partial class VodDetails : ObservableObject
{
    public VodDetails(PosterItem source)
    {
        Source = source;
        Title = source.Title;
        PosterUrl = source.PosterUrl;
        IsSeries = source.IsSeries;
    }

    public PosterItem Source { get; }
    public bool IsSeries { get; }
    public string Title { get; }
    public string? PosterUrl { get; }

    public Movie? Movie => Source.Item as Movie;
    public Series? Series => Source.Item as Series;
    public MovieDetails? MovieInfo { get; set; }
    public SeriesDetails? SeriesInfo { get; set; }

    [ObservableProperty]
    private bool _isLoading = true;

    [ObservableProperty]
    private string? _error;

    [ObservableProperty]
    private string? _originalTitle;

    [ObservableProperty]
    private string? _backdropUrl;

    /// <summary>"2021 · 1h 52min · Ação · ★ 7,3".</summary>
    [ObservableProperty]
    private string? _meta;

    [ObservableProperty]
    private string? _plot;

    [ObservableProperty]
    private string? _director;

    [ObservableProperty]
    private string? _cast;

    [ObservableProperty]
    private string? _trailerUrl;

    [ObservableProperty]
    private bool _isFavorite;

    /// <summary>"Assistir", "Continuar de 42:10", "Assistir T1 · E1", "Continuar T2 · E5".</summary>
    [ObservableProperty]
    private string _playLabel = "Assistir";

    /// <summary>A movie with a saved position also offers starting over.</summary>
    [ObservableProperty]
    private bool _canPlayFromStart;

    /// <summary>How much of the movie was watched (0 hides the bar).</summary>
    [ObservableProperty]
    private double _progress;

    public ObservableCollection<SeasonItem> Seasons { get; } = [];

    [ObservableProperty]
    private SeasonItem? _selectedSeason;

    [ObservableProperty]
    private IReadOnlyList<EpisodeItem> _episodes = [];

    public bool HasSeasons => Seasons.Count > 1;

    public void SeasonsChanged() => OnPropertyChanged(nameof(HasSeasons));
}

/// <summary>What the player is showing in the movie and series sections.</summary>
public sealed record VodPlayback(
    string Key,
    string Url,
    string Title,
    string? Subtitle,
    string? PosterUrl,
    long DurationHintMs,
    long? SeriesId = null,
    string? SeriesName = null,
    int? Season = null,
    int? Episode = null);
