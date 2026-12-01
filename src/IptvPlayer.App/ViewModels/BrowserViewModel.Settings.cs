using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using IptvPlayer.App.Services;
using IptvPlayer.Core;
using IptvPlayer.Core.Epg;
using IptvPlayer.Core.Library;
using IptvPlayer.Core.Xtream;

namespace IptvPlayer.App.ViewModels;

/// <summary>A category as offered in Configurações → Categorias.</summary>
public sealed record CategoryChoice(string Id, string Name, int Count);

/// <summary>
/// What the Configurações window changes on the main screen: hidden categories, the guide correction,
/// the history, the last channel at startup and the notice of a new version.
/// </summary>
public sealed partial class BrowserViewModel
{
    private HashSet<string> _hiddenLive = null!;
    private HashSet<string> _hiddenMovies = null!;
    private HashSet<string> _hiddenSeries = null!;
    private bool _startPlaybackDone;

    public AppEnvironment Env { get; }

    /// <summary>Asks the screen to open Configurações on a page (the "categorias escondidas" links).</summary>
    public event Action<SettingsPage, AppSection>? SettingsRequested;

    /// <summary>A new list of channels, movies or series is in (Configurações → Categorias shows it).</summary>
    public event Action<AppSection>? CatalogChanged;

    private void RaiseCatalogChanged(AppSection section) => CatalogChanged?.Invoke(section);

    /// <summary>Categories of the live list hidden by the user (they are not in the side list).</summary>
    [ObservableProperty]
    private int _hiddenLiveCount;

    /// <summary>The same for the movie or series section on screen.</summary>
    [ObservableProperty]
    private int _hiddenVodCount;

    public string HiddenLiveText => HiddenText(HiddenLiveCount);
    public string HiddenVodText => HiddenText(HiddenVodCount);

    partial void OnHiddenLiveCountChanged(int value) => OnPropertyChanged(nameof(HiddenLiveText));
    partial void OnHiddenVodCountChanged(int value) => OnPropertyChanged(nameof(HiddenVodText));

    private static string HiddenText(int count) =>
        count == 1 ? "1 categoria escondida" : $"{count} categorias escondidas";

    /// <summary>A newer version is out (a dot on the account button and a line in its menu).</summary>
    [ObservableProperty]
    private bool _hasUpdate;

    private void InitSettings()
    {
        _hiddenLive = [.. _profile.HiddenLiveCategories];
        _hiddenMovies = [.. _profile.HiddenMovieCategories];
        _hiddenSeries = [.. _profile.HiddenSeriesCategories];
        Env.Updates.Changed += OnUpdatesChanged;
        HasUpdate = Env.Updates.Available is not null;
    }

    private void StopSettings() => Env.Updates.Changed -= OnUpdatesChanged;

    private void OnUpdatesChanged() => HasUpdate = Env.Updates.Available is not null;

    [RelayCommand]
    private void ManageCategories() => SettingsRequested?.Invoke(SettingsPage.Categorias, Section);

    // ---- Account (for the Conta page) ---------------------------------------------------------

    public XtreamAccount Login => _client.Account;
    public AccountInfo? AccountInfo => _account;
    public int ChannelCount => _catalog.Channels.Count;
    public DateTimeOffset ListFetchedAt => _catalog.FetchedAt;

    // ---- Hidden categories ----------------------------------------------------------------------

    private HashSet<string> HiddenSet(AppSection section) => section switch
    {
        AppSection.Live => _hiddenLive,
        AppSection.Movies => _hiddenMovies,
        _ => _hiddenSeries,
    };

    private List<string> HiddenList(AppSection section) => section switch
    {
        AppSection.Live => _profile.HiddenLiveCategories,
        AppSection.Movies => _profile.HiddenMovieCategories,
        _ => _profile.HiddenSeriesCategories,
    };

    public bool IsCategoryHidden(AppSection section, string categoryId) => HiddenSet(section).Contains(categoryId);

    /// <summary>The categories of a section as they come from the provider (the ones with something in them).</summary>
    public IReadOnlyList<CategoryChoice> CategoryChoices(AppSection section) => section switch
    {
        AppSection.Live => _catalog.VisibleCategories.Select(c => new CategoryChoice(c.Id, c.Name, _catalog.CountIn(c.Id))).ToList(),
        AppSection.Movies => _movies.VisibleCategories.Select(c => new CategoryChoice(c.Id, c.Name, _movies.CountIn(c.Id))).ToList(),
        _ => _seriesCatalog.VisibleCategories.Select(c => new CategoryChoice(c.Id, c.Name, _seriesCatalog.CountIn(c.Id))).ToList(),
    };

    /// <summary>Makes sure the movie or series list saved on disk is loaded (Configurações may open before the tab).</summary>
    public Task LoadCategoriesAsync(AppSection section) =>
        section == AppSection.Live ? Task.CompletedTask : LoadVodFromDiskAsync(section);

    /// <summary>Downloads the movie or series list now, for a section never opened on this computer.</summary>
    public Task DownloadCategoriesAsync(AppSection section) =>
        section == AppSection.Live ? RefreshCatalogAsync() : RefreshVodAsync(section);

    public bool IsDownloading(AppSection section) => section switch
    {
        AppSection.Live => _refreshing,
        AppSection.Movies => _moviesRefreshing,
        _ => _seriesRefreshing,
    };

    [RelayCommand]
    private void HideCategory(CategoryItem? category)
    {
        if (category is null || category.IsSpecial) return;
        SetCategoriesHidden(IsVodSection ? Section : AppSection.Live, [category.Id], hidden: true);
    }

    /// <summary>Hides or shows categories; the side list, the open category and the search follow at once.</summary>
    public void SetCategoriesHidden(AppSection section, IEnumerable<string> categoryIds, bool hidden)
    {
        var set = HiddenSet(section);
        var changed = 0;
        foreach (var id in categoryIds)
        {
            if (hidden ? set.Add(id) : set.Remove(id)) changed++;
        }
        if (changed == 0) return;

        var list = HiddenList(section);
        list.Clear();
        list.AddRange(set);
        SaveProfileSoon();
        Log.Info($"{(hidden ? "Escondeu" : "Mostrou")} {changed} categoria(s) de {SectionName(section)}; escondidas agora: {set.Count}");

        // Rebuilding the side list also runs the search again when there is one (or ends it, when the
        // open category was the one hidden).
        if (section == AppSection.Live)
        {
            RebuildLiveCategories();
        }
        else if (Section == section)
        {
            BuildVodCategories();
            if (IsSearching) _ = RunVodSearchAsync();
        }
    }

    private static string SectionName(AppSection section) => section switch
    {
        AppSection.Live => "ao vivo",
        AppSection.Movies => "filmes",
        _ => "séries",
    };

    // ---- Guide correction -----------------------------------------------------------------------

    public int GuideShiftMinutes => _profile.GuideShiftMinutes;

    /// <summary>Moves every time of this account's guide; what is on now, the rows and the schedule follow at once.</summary>
    public void SetGuideShift(int minutes)
    {
        minutes = Math.Clamp(minutes, -Profile.MaxGuideShiftMinutes, Profile.MaxGuideShiftMinutes);
        var old = _profile.GuideShiftMinutes;
        if (minutes == old) return;
        _profile.GuideShiftMinutes = minutes;
        SaveProfileSoon();
        Log.Info($"Ajuste do horário do guia: {EpgText.Shift(minutes)}");

        var delta = TimeSpan.FromMinutes(minutes - old);
        foreach (var id in _panelGuides.Keys.ToList())
        {
            var entry = _panelGuides[id];
            _panelGuides[id] = (entry.Fetched, Schedule.Shifted(entry.List, delta));
        }
        if (_guide is { } guide)
        {
            ApplyGuide(guide); // the same guide, read with the new correction
        }
        else
        {
            ApplyGuideTo(Channels);
            _ = LoadPlayingGuideAsync(NowPlaying);
        }
    }

    /// <summary>The guide on screen right now, for the Guia page: "Guia de hoje às 14:20 · 4.578 canais".</summary>
    public string GuideSummary => _guide is { } g
        ? $"{GuideStatus ?? "Guia carregado"} · {g.ChannelCount:N0} canais com programação"
        : GuideStatus ?? "Ainda não há guia de programação nesta conta.";

    public Task DownloadGuideNowAsync() => _online ? DownloadGuideAsync(force: true) : Task.CompletedTask;

    public bool IsGuideDownloading => _guideBusy;

    // ---- History ----------------------------------------------------------------------------------

    public int RecentsCount => _profile.Recents.Count;
    public int WatchingCount => _profile.Watching.Count;

    public void ClearRecents()
    {
        _profile.Recents.Clear();
        Recents.Count = 0;
        if (SelectedCategory == Recents && !IsSearching) RefreshChannelList();
        SaveProfileSoon();
        Log.Info("Últimos assistidos apagados");
    }

    /// <summary>Forgets where every movie and episode stopped: "Continuar assistindo", the bars and the "Visto" marks.</summary>
    public void ClearVodProgress()
    {
        _profile.Watching.Clear();
        SaveProfileSoon();
        if (IsVodSection && !IsVodPlaying) RefreshVodProgressViews();
        Log.Info("Progresso de filmes e séries apagado");
    }

    // ---- The last channel at startup ----------------------------------------------------------

    /// <summary>Once, when the list first shows up: plays the channel watched last, if the user asked for it.</summary>
    private void PlayLastChannelOnce()
    {
        if (_startPlaybackDone) return;
        _startPlaybackDone = true;
        if (!Env.Settings.Current.PlayLastChannelOnStart) return;
        // Once the screen has finished showing up, so the opening is not any slower for it.
        System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeAsync(() =>
        {
            if (NowPlaying is not null || !IsLiveSection || IsPlayerShutDown) return; // the user was faster
            var last = _profile.Recents.Select(r => _items.GetValueOrDefault(r.Id)).FirstOrDefault(i => i is not null);
            if (last is null) return;
            Log.Info($"Abrindo o último canal assistido: {last.Name}");
            Play(last);
            if (Channels.FirstOrDefault(c => ReferenceEquals(c, last)) is { } row) SelectedChannel = row;
        }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    }
}
