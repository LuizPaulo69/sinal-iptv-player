using System.Collections.ObjectModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using IptvPlayer.Core;
using IptvPlayer.Core.Library;
using IptvPlayer.Core.Vod;
using IptvPlayer.Core.Xtream;

namespace IptvPlayer.App.ViewModels;

/// <summary>
/// Movies and series: the two catalogs (saved on disk, refreshed in the background), their categories,
/// the poster grid, search, favorites, "Continuar assistindo" and the page of each movie or series.
/// Playing them is in BrowserViewModel.VodPlayer.cs.
/// </summary>
public sealed partial class BrowserViewModel
{
    private const int MaxVodSearchResults = 500;
    private static readonly TimeSpan VodMaxAge = TimeSpan.FromHours(12);

    private VodCatalog<Movie> _movies = VodCatalog<Movie>.Empty;
    private VodCatalog<Series> _seriesCatalog = VodCatalog<Series>.Empty;
    private bool _moviesFromDisk, _seriesFromDisk;
    private bool _moviesRefreshing, _seriesRefreshing;
    private string? _lastMovieCategory, _lastSeriesCategory;
    private readonly Dictionary<long, MovieDetails?> _movieInfo = [];
    private readonly Dictionary<long, SeriesDetails?> _seriesInfo = [];
    private CancellationTokenSource? _detailsCts;
    private CancellationTokenSource? _vodSearchCts;

    [ObservableProperty]
    private AppSection _section = AppSection.Live;

    public bool IsLiveSection => Section == AppSection.Live;
    public bool IsVodSection => Section != AppSection.Live;
    public bool IsMoviesSection => Section == AppSection.Movies;
    public bool IsSeriesSection => Section == AppSection.Series;

    /// <summary>The poster grid or a movie/series page is on screen (not the player).</summary>
    public bool IsVodPage => IsVodSection && !IsVodPlaying;

    public string SearchPlaceholder => Section switch
    {
        AppSection.Movies => "Buscar filme",
        AppSection.Series => "Buscar série",
        _ => "Buscar canal",
    };

    /// <summary>The two status lines at the top: the list and the guide, or the movie/series list.</summary>
    public string? TopStatus => IsVodSection ? VodStatus : ListStatus;
    public string? TopStatusDetail => IsVodSection ? null : GuideStatus;

    partial void OnSectionChanged(AppSection value)
    {
        OnPropertyChanged(nameof(IsLiveSection));
        OnPropertyChanged(nameof(IsVodSection));
        OnPropertyChanged(nameof(IsMoviesSection));
        OnPropertyChanged(nameof(IsSeriesSection));
        OnPropertyChanged(nameof(IsVodPage));
        OnPropertyChanged(nameof(SearchPlaceholder));
        OnPropertyChanged(nameof(TopStatus));
        OnPropertyChanged(nameof(TopStatusDetail));
    }

    partial void OnListStatusChanged(string? value) => OnPropertyChanged(nameof(TopStatus));
    partial void OnGuideStatusChanged(string? value) => OnPropertyChanged(nameof(TopStatusDetail));
    partial void OnVodStatusChanged(string? value) => OnPropertyChanged(nameof(TopStatus));

    [ObservableProperty]
    private string? _vodStatus;

    [ObservableProperty]
    private bool _isVodBusy;

    /// <summary>No list at all yet for this section (first download).</summary>
    [ObservableProperty]
    private bool _isVodLoading;

    /// <summary>The first download of the list failed: the page offers to try again.</summary>
    [ObservableProperty]
    private bool _isVodFailed;

    public ObservableCollection<CategoryItem> VodCategories { get; } = [];

    [ObservableProperty]
    private CategoryItem? _selectedVodCategory;

    [ObservableProperty]
    private IReadOnlyList<PosterItem> _vodItems = [];

    [ObservableProperty]
    private string _vodTitle = "";

    [ObservableProperty]
    private string _vodCount = "";

    [ObservableProperty]
    private string? _vodMessage;

    [ObservableProperty]
    private VodDetails? _details;

    // ---- Sections ------------------------------------------------------------------------------

    [RelayCommand]
    private async Task ShowSectionAsync(AppSection section)
    {
        if (IsVodPlaying) await StopVodAsync();
        if (section == Section)
        {
            Details = null; // the tab of the open section goes back to the grid
            return;
        }

        IsFullScreen = false;
        if (section != AppSection.Live && (CanStop || Look == PlayerLook.Problem))
            await StopAsync(); // one player: the channel stops when the movies or series open

        ClearSearchQuietly();
        Details = null;
        IsVodFailed = false;
        Section = section;
        if (section == AppSection.Live)
        {
            RefreshChannelList();
            return;
        }
        await OpenVodSectionAsync(section);
    }

    private void ClearSearchQuietly()
    {
        _searchTimer.Stop();
        _searchCts?.Cancel();
        _vodSearchCts?.Cancel();
        if (SearchText.Length == 0) return;
#pragma warning disable MVVMTK0034 // on purpose: no search must run for the section being left
        _searchText = "";
#pragma warning restore MVVMTK0034
        OnPropertyChanged(nameof(SearchText));
        OnPropertyChanged(nameof(IsSearching));
    }

    /// <summary>The list saved on disk, the first time the section is needed in this session. No network.</summary>
    private async Task LoadVodFromDiskAsync(AppSection section)
    {
        if (section == AppSection.Movies && !_moviesFromDisk)
        {
            _moviesFromDisk = true;
            var saved = await Task.Run(() => _data.Vod.LoadMoviesAsync());
            if (saved is not null && _movies.Items.Count == 0)
            {
                _movies = saved;
                RaiseCatalogChanged(AppSection.Movies);
            }
        }
        else if (section == AppSection.Series && !_seriesFromDisk)
        {
            _seriesFromDisk = true;
            var saved = await Task.Run(() => _data.Vod.LoadSeriesAsync());
            if (saved is not null && _seriesCatalog.Items.Count == 0)
            {
                _seriesCatalog = saved;
                RaiseCatalogChanged(AppSection.Series);
            }
        }
    }

    private async Task OpenVodSectionAsync(AppSection section)
    {
        var movies = section == AppSection.Movies;
        await LoadVodFromDiskAsync(section);
        if (Section != section) return;

        var count = movies ? _movies.Items.Count : _seriesCatalog.Items.Count;
        var fetched = movies ? _movies.FetchedAt : _seriesCatalog.FetchedAt;
        VodStatus = count > 0 ? $"{(movies ? "Filmes" : "Séries")} de {When(fetched)}" : null;
        IsVodLoading = count == 0;
        BuildVodCategories();
        if (count == 0 || DateTimeOffset.Now - fetched > VodMaxAge) _ = RefreshVodAsync(section);
    }

    /// <summary>Downloads the movie or series list again (the "Atualizar" button, or when it is old).</summary>
    private async Task RefreshVodAsync(AppSection section)
    {
        var movies = section == AppSection.Movies;
        if (movies ? _moviesRefreshing : _seriesRefreshing) return;
        if (movies) _moviesRefreshing = true;
        else _seriesRefreshing = true;
        IsVodBusy = true;

        var what = movies ? "filmes" : "séries";
        if (Section == section)
        {
            VodStatus = $"Atualizando os {what}…";
            if (IsVodFailed)
            {
                IsVodFailed = false;
                VodMessage = null;
                IsVodLoading = true;
            }
        }
        var clock = Stopwatch.StartNew();
        try
        {
            var progress = new Progress<CatalogProgress>(p =>
            {
                if (Section != section) return;
                VodStatus = p.CategoriesTotal > 0
                    ? $"Baixando {what}: categoria {p.CategoriesDone} de {p.CategoriesTotal}…"
                    : string.Format(PtBr, "Baixando {0}… {1:0.0} MB", what, p.Bytes / 1048576.0);
            });
            using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            if (movies)
            {
                var fresh = await Task.Run(() => VodLoader.LoadMoviesAsync(_client, progress, cts.Token));
                var changed = fresh.Fingerprint != _movies.Fingerprint;
                _movies = fresh;
                Log.Info($"Filmes baixados: {fresh.Items.Count} em {fresh.Categories.Count} categorias, {clock.ElapsedMilliseconds} ms");
                _ = Task.Run(async () =>
                {
                    try { await _data.Vod.SaveMoviesAsync(fresh); }
                    catch (Exception e) { Log.Warn("Não consegui salvar os filmes no disco", e); }
                });
                if (changed && Section == section) BuildVodCategories();
                if (changed) RaiseCatalogChanged(AppSection.Movies);
            }
            else
            {
                var fresh = await Task.Run(() => VodLoader.LoadSeriesAsync(_client, progress, cts.Token));
                var changed = fresh.Fingerprint != _seriesCatalog.Fingerprint;
                _seriesCatalog = fresh;
                Log.Info($"Séries baixadas: {fresh.Items.Count} em {fresh.Categories.Count} categorias, {clock.ElapsedMilliseconds} ms");
                _ = Task.Run(async () =>
                {
                    try { await _data.Vod.SaveSeriesAsync(fresh); }
                    catch (Exception e) { Log.Warn("Não consegui salvar as séries no disco", e); }
                });
                if (changed && Section == section) BuildVodCategories();
                if (changed) RaiseCatalogChanged(AppSection.Series);
            }
            if (Section == section)
            {
                VodStatus = $"{(movies ? "Filmes atualizados" : "Séries atualizadas")} às {DateTime.Now:HH:mm}";
                var total = movies ? _movies.Items.Count : _seriesCatalog.Items.Count;
                if (total == 0 && SelectedVodCategory is null)
                    VodMessage = movies ? "O provedor não mandou nenhum filme para esta conta." : "O provedor não mandou nenhuma série para esta conta.";
            }
        }
        catch (Exception e) when (e is XtreamException or OperationCanceledException)
        {
            var message = e is XtreamException xe ? xe.Message : $"A lista de {what} demorou demais para chegar.";
            Log.Warn($"Falha ao baixar {what}", e);
            var empty = movies ? _movies.Items.Count == 0 : _seriesCatalog.Items.Count == 0;
            if (Section == section)
            {
                VodStatus = $"Não consegui atualizar os {what} ({message.TrimEnd('.')}).";
                if (empty && SelectedVodCategory is null)
                {
                    VodMessage = message;
                    IsVodFailed = true;
                }
            }
        }
        finally
        {
            if (movies) _moviesRefreshing = false;
            else _seriesRefreshing = false;
            IsVodBusy = _moviesRefreshing || _seriesRefreshing;
            if (Section == section) IsVodLoading = false;
        }
    }

    // ---- Categories and the poster grid ---------------------------------------------------------

    private void BuildVodCategories()
    {
        var movies = IsMoviesSection;
        var keep = SelectedVodCategory?.Id ?? (movies ? _lastMovieCategory : _lastSeriesCategory);
        var continueCount = ContinueEntries().Count;
        var favorites = movies ? _profile.FavoriteMovies : _profile.FavoriteSeries;

        VodCategories.Clear();
        var continueItem = new CategoryItem(CategoryItem.ContinueId, "Continuar assistindo", "", "SUA LISTA") { Count = continueCount };
        var favoritesItem = new CategoryItem(CategoryItem.FavoritesId, "Favoritos", "", "SUA LISTA") { Count = favorites.Count };
        VodCategories.Add(continueItem);
        VodCategories.Add(favoritesItem);
        var hidden = movies ? _hiddenMovies : _hiddenSeries;
        var all = movies ? _movies.VisibleCategories : _seriesCatalog.VisibleCategories;
        var categories = all.Where(c => !hidden.Contains(c.Id)).ToList();
        foreach (var c in categories)
            VodCategories.Add(new CategoryItem(c.Id, c.Name) { Count = movies ? _movies.CountIn(c.Id) : _seriesCatalog.CountIn(c.Id) });
        HiddenVodCount = all.Count - categories.Count;

        if (all.Count == 0 && continueCount == 0 && keep is null or CategoryItem.FavoritesId)
        {
            // The list is still on its way (or did not come): nothing picked yet, so the first
            // category is picked when it arrives (and not the empty favorites for good).
            SelectedVodCategory = null;
            VodItems = [];
            VodTitle = movies ? "Filmes" : "Séries";
            VodCount = "";
            VodMessage = null;
            return;
        }

        var pick = VodCategories.FirstOrDefault(c => c.Id == keep)
                   ?? (continueCount > 0 ? continueItem : VodCategories.FirstOrDefault(c => !c.IsSpecial) ?? favoritesItem);
        if (ReferenceEquals(pick, SelectedVodCategory)) ShowVodCategory(pick);
        else SelectedVodCategory = pick;
    }

    partial void OnSelectedVodCategoryChanged(CategoryItem? value)
    {
        if (value is null) return;
        if (IsMoviesSection) _lastMovieCategory = value.Id;
        else _lastSeriesCategory = value.Id;
        if (SearchText.Length > 0) ClearSearchQuietly();
        Details = null;
        ShowVodCategory(value);
    }

    private void ShowVodCategory(CategoryItem category)
    {
        var movies = IsMoviesSection;
        List<PosterItem> items;
        if (category.Id == CategoryItem.ContinueId)
        {
            items = ContinueEntries();
            category.Count = items.Count;
            VodMessage = items.Count == 0
                ? (movies ? "Os filmes que você parar no meio aparecem aqui." : "As séries que você está assistindo aparecem aqui.")
                : null;
        }
        else if (category.Id == CategoryItem.FavoritesId)
        {
            var ids = movies ? _profile.FavoriteMovies : _profile.FavoriteSeries;
            items = ids.Select(id => movies ? (IVodItem?)_movies.Find(id) : _seriesCatalog.Find(id))
                .OfType<IVodItem>().Select(MakePoster).ToList();
            category.Count = items.Count;
            VodMessage = items.Count == 0 ? "Nenhum favorito ainda. Abra um título e toque em Favoritar." : null;
        }
        else
        {
            items = (movies ? _movies.InCategory(category.Id).Cast<IVodItem>() : _seriesCatalog.InCategory(category.Id))
                .Select(MakePoster).ToList();
            VodMessage = items.Count == 0 ? "Nada nesta categoria." : null;
        }
        VodItems = items;
        VodTitle = category.Name;
        VodCount = CountText(items.Count, movies);
    }

    private static string CountText(int count, bool movies) => count switch
    {
        1 => movies ? "1 filme" : "1 série",
        _ => string.Format(PtBr, movies ? "{0:N0} filmes" : "{0:N0} séries", count),
    };

    private PosterItem MakePoster(IVodItem item)
    {
        int? year;
        double? rating;
        long? movieId = null;
        switch (item)
        {
            case Movie m:
                (year, rating, movieId) = (m.Year, m.Rating, m.StreamId);
                break;
            case Series s:
                (year, rating) = (s.Year, s.Rating);
                break;
            default:
                (year, rating) = (null, null);
                break;
        }
        var subtitle = string.Join(" · ", new[] { year?.ToString(System.Globalization.CultureInfo.InvariantCulture), VodText.Rating(rating) }
            .Where(s => s is not null));
        var poster = new PosterItem(item, subtitle.Length == 0 ? null : subtitle)
        {
            IsFavorite = item is Movie ? _profile.FavoriteMovies.Contains(item.Id) : _profile.FavoriteSeries.Contains(item.Id),
        };
        if (movieId is { } id && WatchRules.ResumeAt(_profile.Progress(WatchRules.MovieKey(id))) is not null)
            poster.Progress = _profile.Progress(WatchRules.MovieKey(id))!.Fraction;
        return poster;
    }

    /// <summary>"Continuar assistindo" of the open section, most recent first.</summary>
    private List<PosterItem> ContinueEntries()
    {
        var movies = IsMoviesSection;
        var list = new List<PosterItem>();
        foreach (var (key, state) in _profile.ContinueWatching())
        {
            var left = state.DurationMs > state.PositionMs ? $"Faltam {VodText.Duration((int)((state.DurationMs - state.PositionMs) / 1000))}" : null;
            if (movies && state.SeriesId is null && key.StartsWith('f') && long.TryParse(key[1..], out var movieId))
            {
                var movie = _movies.Find(movieId) ?? new Movie(movieId, state.Title, "", state.PosterUrl, null, null, null, null);
                list.Add(new PosterItem(movie, left) { Progress = state.Fraction, IsFavorite = _profile.FavoriteMovies.Contains(movieId) });
            }
            else if (!movies && state.SeriesId is { } seriesId && key.StartsWith('e') && long.TryParse(key[1..], out var episodeId))
            {
                var series = _seriesCatalog.Find(seriesId)
                             ?? new Series(seriesId, state.SeriesName ?? state.Title, "", state.PosterUrl, null, null, null, null, null);
                var code = state.Season is { } s && state.Episode is { } e ? VodText.EpisodeCode(s, e) : null;
                PosterItem poster;
                if (WatchRules.ResumeAt(state) is not null)
                {
                    // Halfway through an episode.
                    poster = new PosterItem(series, left) { Progress = state.Fraction, Badge = code, EpisodeId = episodeId };
                }
                else if (state.Finished)
                {
                    // Watched to the end: the one after it (known when the series was opened in this session).
                    var next = EpisodeAfter(seriesId, episodeId);
                    poster = new PosterItem(series, "Próximo episódio")
                    {
                        Badge = next is null ? null : VodText.EpisodeCode(next.Season, next.Number),
                        EpisodeId = next?.Id,
                    };
                }
                else
                {
                    // Just started (the next one began by itself and was left right away).
                    poster = new PosterItem(series, "Próximo episódio") { Badge = code, EpisodeId = episodeId };
                }
                poster.IsFavorite = _profile.FavoriteSeries.Contains(seriesId);
                list.Add(poster);
            }
        }
        return list;
    }

    private Episode? EpisodeAfter(long seriesId, long episodeId)
    {
        if (_seriesInfo.GetValueOrDefault(seriesId) is not { } info) return null;
        var all = info.Seasons.SelectMany(s => s.Episodes).ToList();
        var index = all.FindIndex(e => e.Id == episodeId);
        return index >= 0 && index + 1 < all.Count ? all[index + 1] : null;
    }

    private async Task RunVodSearchAsync()
    {
        _vodSearchCts?.Cancel();
        var cts = _vodSearchCts = new CancellationTokenSource();
        var text = SearchText.Trim();
        if (text.Length == 0)
        {
            if (SelectedVodCategory is { } category) ShowVodCategory(category);
            return;
        }

        var movies = IsMoviesSection;
        var moviesCatalog = _movies;
        var seriesCatalog = _seriesCatalog;
        var hidden = (movies ? _hiddenMovies : _hiddenSeries).ToHashSet();
        var results = await Task.Run(() => movies
            ? moviesCatalog.Search(text, MaxVodSearchResults, hidden).Cast<IVodItem>().ToList()
            : seriesCatalog.Search(text, MaxVodSearchResults, hidden).Cast<IVodItem>().ToList());
        if (cts.IsCancellationRequested || text != SearchText.Trim() || movies != IsMoviesSection) return;

        Details = null;
        VodItems = results.Select(MakePoster).ToList();
        VodTitle = "Busca";
        VodCount = results.Count >= MaxVodSearchResults ? $"{MaxVodSearchResults}+ resultados"
            : results.Count == 1 ? "1 resultado"
            : $"{results.Count} resultados";
        VodMessage = results.Count == 0 ? $"Nada com “{text}”." : null;
    }

    // ---- The page of a movie or series -------------------------------------------------------------

    [RelayCommand]
    private async Task OpenPosterAsync(PosterItem? item)
    {
        if (item is null) return;
        _detailsCts?.Cancel();
        var cts = _detailsCts = new CancellationTokenSource();
        var details = new VodDetails(item) { IsFavorite = item.IsFavorite };
        FillFromList(details);
        if (item.Item is Movie listed) RefreshMovieResume(details, listed); // "Continuar de …" right away
        Details = details;

        try
        {
            switch (item.Item)
            {
                case Movie movie:
                {
                    var info = await MovieInfoAsync(movie.StreamId, cts.Token);
                    if (cts.IsCancellationRequested) return;
                    details.MovieInfo = info;
                    FillMovie(details, movie, info);
                    break;
                }
                case Series series:
                {
                    var info = await SeriesInfoAsync(series, cts.Token);
                    if (cts.IsCancellationRequested) return;
                    details.SeriesInfo = info;
                    FillSeries(details, series, info, item.EpisodeId);
                    break;
                }
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (XtreamException e)
        {
            Log.Warn($"Detalhes de {item.Title} não vieram", e);
            details.Error = e.Message;
            if (item.Item is Series) details.PlayLabel = "";
        }
        finally
        {
            if (!cts.IsCancellationRequested) details.IsLoading = false;
        }
    }

    [RelayCommand]
    private void CloseDetails()
    {
        _detailsCts?.Cancel();
        Details = null;
    }

    private async Task<MovieDetails?> MovieInfoAsync(long id, CancellationToken ct)
    {
        if (_movieInfo.TryGetValue(id, out var known)) return known;
        var info = await Task.Run(() => _client.GetMovieDetailsAsync(id, ct), ct);
        _movieInfo[id] = info;
        return info;
    }

    private async Task<SeriesDetails?> SeriesInfoAsync(Series series, CancellationToken ct)
    {
        if (_seriesInfo.TryGetValue(series.SeriesId, out var known)) return known;
        var info = await Task.Run(() => _client.GetSeriesDetailsAsync(series.SeriesId, series.Name, ct), ct);
        _seriesInfo[series.SeriesId] = info;
        return info;
    }

    private static void FillFromList(VodDetails d)
    {
        switch (d.Source.Item)
        {
            case Movie m:
                d.Meta = Join(m.Year?.ToString(System.Globalization.CultureInfo.InvariantCulture), VodText.Rating(m.Rating));
                break;
            case Series s:
                d.Meta = Join(s.Year?.ToString(System.Globalization.CultureInfo.InvariantCulture), s.Genre, VodText.Rating(s.Rating));
                d.Plot = s.Plot;
                break;
        }
    }

    private void FillMovie(VodDetails d, Movie movie, MovieDetails? info)
    {
        var year = movie.Year ?? (info?.ReleaseDate is { Length: >= 4 } date && int.TryParse(date[..4], out var y) ? y : null);
        d.Meta = Join(year?.ToString(System.Globalization.CultureInfo.InvariantCulture), VodText.Duration(info?.DurationSeconds),
            info?.Genre, VodText.Rating(info?.Rating ?? movie.Rating));
        if (info?.OriginalName is { } original && !string.Equals(original, movie.Name, StringComparison.OrdinalIgnoreCase))
            d.OriginalTitle = original;
        d.BackdropUrl = info?.BackdropUrl;
        d.Plot = info?.Plot;
        d.Director = info?.Director;
        d.Cast = info?.Cast;
        d.TrailerUrl = info?.TrailerUrl;
        RefreshMovieResume(d, movie);
    }

    private void RefreshMovieResume(VodDetails d, Movie movie)
    {
        var state = _profile.Progress(WatchRules.MovieKey(movie.StreamId));
        var resume = WatchRules.ResumeAt(state);
        d.PlayLabel = resume is { } at ? $"Continuar de {VodText.Clock(at)}" : state?.Finished == true ? "Assistir de novo" : "Assistir";
        d.CanPlayFromStart = resume is not null;
        d.Progress = resume is not null ? state!.Fraction : 0;
    }

    private void FillSeries(VodDetails d, Series series, SeriesDetails? info, long? preferEpisode)
    {
        var seasons = info?.Seasons ?? [];
        d.Meta = Join(series.Year?.ToString(System.Globalization.CultureInfo.InvariantCulture),
            seasons.Count switch { 0 => null, 1 => "1 temporada", var n => $"{n} temporadas" },
            info?.Genre ?? series.Genre, VodText.Rating(info?.Rating ?? series.Rating));
        d.BackdropUrl = info?.BackdropUrl;
        d.Plot = info?.Plot ?? series.Plot;
        d.Director = info?.Director;
        d.Cast = info?.Cast;
        d.TrailerUrl = info?.TrailerUrl;

        d.Seasons.Clear();
        foreach (var season in seasons) d.Seasons.Add(new SeasonItem(season));
        d.SeasonsChanged();
        if (seasons.Count == 0 || seasons.All(s => s.Episodes.Count == 0))
        {
            d.Error = "Esta série ainda não tem episódios no provedor.";
            d.PlayLabel = "";
            return;
        }

        var next = NextEpisodeToWatch(seasons, preferEpisode);
        var state = _profile.Progress(WatchRules.EpisodeKey(next.Id));
        var resume = WatchRules.ResumeAt(state);
        d.PlayLabel = resume is not null
            ? $"Continuar {VodText.EpisodeCode(next.Season, next.Number)}"
            : $"Assistir {VodText.EpisodeCode(next.Season, next.Number)}";
        SelectSeason(d, d.Seasons.FirstOrDefault(s => s.Season.Number == next.Season) ?? d.Seasons[0], next.Id);
    }

    /// <summary>
    /// The episode "Assistir" plays: the one asked for, or the one left halfway, or the one after the
    /// last finished, or the first.
    /// </summary>
    private Episode NextEpisodeToWatch(IReadOnlyList<Season> seasons, long? preferEpisode)
    {
        var all = seasons.SelectMany(s => s.Episodes).ToList();
        if (preferEpisode is { } wanted && all.FirstOrDefault(e => e.Id == wanted) is { } asked) return asked;

        Episode? latest = null;
        WatchState? latestState = null;
        foreach (var e in all)
        {
            if (_profile.Progress(WatchRules.EpisodeKey(e.Id)) is not { } state) continue;
            if (latestState is not null && state.At <= latestState.At) continue;
            latest = e;
            latestState = state;
        }
        if (latest is null) return all[0];
        if (!latestState!.Finished && latestState.PositionMs >= WatchRules.MinResumeMs) return latest;
        var index = all.IndexOf(latest);
        return latestState.Finished && index + 1 < all.Count ? all[index + 1] : latest;
    }

    [RelayCommand]
    private void SelectSeasonItem(SeasonItem? season)
    {
        if (Details is { } d && season is not null) SelectSeason(d, season, null);
    }

    private void SelectSeason(VodDetails d, SeasonItem season, long? nextEpisodeId)
    {
        foreach (var s in d.Seasons) s.IsSelected = ReferenceEquals(s, season);
        d.SelectedSeason = season;
        var nextId = nextEpisodeId ?? d.Episodes.FirstOrDefault(e => e.IsNext)?.Episode.Id;
        d.Episodes = season.Season.Episodes.Select(e =>
        {
            var state = _profile.Progress(WatchRules.EpisodeKey(e.Id));
            return new EpisodeItem(e, d.BackdropUrl ?? d.PosterUrl)
            {
                Progress = WatchRules.ResumeAt(state) is not null ? state!.Fraction : 0, // a peek leaves no bar
                IsWatched = state?.Finished == true,
                IsNext = e.Id == nextId,
            };
        }).ToList();
    }

    [RelayCommand]
    private void PlayDetails()
    {
        switch (Details)
        {
            case { Movie: { } movie }:
                StartMovie(movie, WatchRules.ResumeAt(_profile.Progress(WatchRules.MovieKey(movie.StreamId))));
                break;
            case { Series: { } series, SeriesInfo: { Seasons.Count: > 0 } info } d:
                if (info.Seasons.All(s => s.Episodes.Count == 0)) return;
                var next = d.Episodes.FirstOrDefault(e => e.IsNext)?.Episode ?? NextEpisodeToWatch(info.Seasons, null);
                StartEpisode(series, next, info, WatchRules.ResumeAt(_profile.Progress(WatchRules.EpisodeKey(next.Id))));
                break;
        }
    }

    [RelayCommand]
    private void PlayFromStart()
    {
        if (Details is { Movie: { } movie }) StartMovie(movie, null);
    }

    [RelayCommand]
    private void PlayEpisode(EpisodeItem? item)
    {
        if (item is null || Details is not { Series: { } series, SeriesInfo: { } info }) return;
        StartEpisode(series, item.Episode, info, WatchRules.ResumeAt(_profile.Progress(WatchRules.EpisodeKey(item.Episode.Id))));
    }

    [RelayCommand]
    private void ToggleVodFavorite(PosterItem? item)
    {
        item ??= Details?.Source;
        if (item is null) return;
        var list = item.IsSeries ? _profile.FavoriteSeries : _profile.FavoriteMovies;
        var now = !list.Remove(item.Id);
        if (now) list.Add(item.Id);
        item.IsFavorite = now;
        if (Details is { } d && d.Source.Id == item.Id) d.IsFavorite = now;
        foreach (var poster in VodItems.Where(p => p.Id == item.Id && p.IsSeries == item.IsSeries)) poster.IsFavorite = now;
        if (VodCategories.FirstOrDefault(c => c.Id == CategoryItem.FavoritesId) is { } favorites) favorites.Count = list.Count;
        SaveProfileSoon();
        Log.Info($"{(now ? "Favoritou" : "Tirou dos favoritos")}: {item.Title}");
    }

    [RelayCommand]
    private void OpenTrailer()
    {
        if (Details?.TrailerUrl is not { } url) return;
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception e)
        {
            Log.Warn("Não consegui abrir o trailer", e);
        }
    }

    /// <summary>After watching: progress bars, "Continuar de …" and the continue list follow along.</summary>
    private void RefreshVodProgressViews()
    {
        if (Details is { Movie: { } movie } dm) RefreshMovieResume(dm, movie);
        if (Details is { Series: { } series, SeriesInfo: { } info } ds)
        {
            var selected = ds.SelectedSeason;
            FillSeries(ds, series, info, null);
            if (selected is not null && ds.Seasons.FirstOrDefault(s => s.Season.Number == selected.Season.Number) is { } same
                && !same.IsSelected)
            {
                SelectSeason(ds, same, null);
            }
        }
        // "Continuar assistindo" changes order and content; any other grid keeps its place and
        // only the bars under the posters move.
        if (SelectedVodCategory is { Id: CategoryItem.ContinueId } category && SearchText.Length == 0)
        {
            ShowVodCategory(category);
        }
        else
        {
            foreach (var poster in VodItems.Where(p => p.Item is Movie))
            {
                var state = _profile.Progress(WatchRules.MovieKey(poster.Id));
                poster.Progress = WatchRules.ResumeAt(state) is not null ? state!.Fraction : 0;
            }
        }
        if (VodCategories.FirstOrDefault(c => c.Id == CategoryItem.ContinueId) is { } cont) cont.Count = ContinueEntries().Count;
    }

    private static string? Join(params string?[] parts)
    {
        var text = string.Join(" · ", parts.Where(p => !string.IsNullOrWhiteSpace(p)));
        return text.Length == 0 ? null : text;
    }
}
