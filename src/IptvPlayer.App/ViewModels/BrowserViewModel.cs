using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using IptvPlayer.App.Services;
using IptvPlayer.Core;
using IptvPlayer.Core.Library;
using IptvPlayer.Core.Xtream;
using LibVLCSharp.Shared;

namespace IptvPlayer.App.ViewModels;

/// <summary>
/// The main screen. This part: the channel catalog (saved on disk, refreshed in the background),
/// categories, search, favorites and recents. The player side is in BrowserViewModel.Player.cs.
/// </summary>
public sealed partial class BrowserViewModel : ObservableObject
{
    private const int MaxSearchResults = 500;
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    private readonly XtreamClient _client;
    private readonly PlayerService _player;
    private readonly AccountData _data;
    private readonly Profile _profile;
    private readonly DispatcherTimer _profileSaveTimer;
    private readonly DispatcherTimer _searchTimer;
    private Catalog _catalog = new([], [], DateTimeOffset.MinValue);
    private Dictionary<long, ChannelItem> _items = [];
    private AccountInfo? _account;
    private CancellationTokenSource? _searchCts;
    private bool _refreshing;

    public BrowserViewModel(XtreamClient client, AccountInfo? account, PlayerService player, AccountData data, Profile profile,
        AppEnvironment env)
    {
        _client = client;
        _player = player;
        _data = data;
        _profile = profile;
        Env = env;

        Favorites = new CategoryItem(CategoryItem.FavoritesId, "Favoritos", "") { Count = profile.Favorites.Count };
        Recents = new CategoryItem(CategoryItem.RecentsId, "Últimos assistidos", "") { Count = profile.Recents.Count };
        Categories.Add(Favorites);
        Categories.Add(Recents);

        _profileSaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };
        _profileSaveTimer.Tick += (_, _) => FlushProfile();

        _searchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
        _searchTimer.Tick += (_, _) =>
        {
            _searchTimer.Stop();
            _ = RunSearchAsync();
        };

        SetAccount(account);
        InitPlayer();
        InitGuide();
        InitVod();
        InitSettings();
    }

    public MediaPlayer MediaPlayer => _player.MediaPlayer;
    public bool IsPlayerShutDown => _player.IsShutDown;

    /// <summary>The video view must let go of the player (app closing).</summary>
    public event Action? DetachVideo
    {
        add => _player.Detaching += value;
        remove => _player.Detaching -= value;
    }

    public event Action? LogoutRequested;

    // ---- Account -------------------------------------------------------------------------------

    [ObservableProperty]
    private string _accountSummary = "";

    [ObservableProperty]
    private bool _accountHasProblem;

    /// <summary>Subscription details from the latest login, or from the saved list when offline.</summary>
    public void SetAccount(AccountInfo? account)
    {
        _account = account;
        if (account is null)
        {
            AccountSummary = "Conta salva neste computador";
            AccountHasProblem = false;
        }
        else
        {
            AccountSummary = Display.AccountSummary(account, DateTimeOffset.Now);
            AccountHasProblem = !account.IsActive || account.ExpiresAt < DateTimeOffset.Now;
        }
        SetFormats(account);
    }

    // ---- Catalog -------------------------------------------------------------------------------

    /// <summary>Small text in the top bar: when the list was updated, or what is happening to it.</summary>
    [ObservableProperty]
    private string? _listStatus;

    [ObservableProperty]
    private bool _isRefreshing;

    /// <summary>True only while there is no list at all yet (first download).</summary>
    [ObservableProperty]
    private bool _isLoadingCategories;

    [ObservableProperty]
    private string? _categoriesMessage;

    /// <summary>Shows the saved list right away (if any), then downloads a fresh one in the background.</summary>
    public async Task StartAsync(Catalog? saved)
    {
        if (saved is not null) await ShowSavedAsync(saved);
        await RefreshCatalogAsync();
    }

    /// <summary>Puts the list saved on disk on screen, without touching the network.</summary>
    public async Task ShowSavedAsync(Catalog saved)
    {
        await ApplyCatalogAsync(saved);
        ListStatus = $"Lista salva de {When(saved.FetchedAt)}";
        Log.Info($"Lista do disco: {saved.Channels.Count} canais, de {saved.FetchedAt.ToLocalTime():dd/MM HH:mm}");
        _ = LoadSavedGuideAsync();
        PlayLastChannelOnce();
    }

    /// <summary>Downloads a fresh list in the background (after the login behind a saved list worked).</summary>
    public Task RefreshListAsync() => RefreshCatalogAsync();

    /// <summary>The saved login stopped working: stop and save, the login form takes over.</summary>
    public async Task CloseForLoginAsync()
    {
        await StopVodAsync();
        StopPlayerTimers();
        StopGuide();
        StopSettings();
        _player.StateChanged -= OnPlayerState;
        FlushProfile();
        IsFullScreen = false;
        await _player.StopAsync();
    }

    /// <summary>Called when the background login says the server cannot be reached right now.</summary>
    public void ShowOffline(string message)
    {
        _online = false;
        ListStatus = $"Sem resposta do servidor ({message.TrimEnd('.')}). Mostrando a lista salva de {When(_catalog.FetchedAt)}.";
    }

    /// <summary>The "Atualizar" button: a new list, then a new guide even if the saved one is recent.</summary>
    [RelayCommand]
    private async Task RefreshAsync()
    {
        if (IsVodSection)
        {
            VodMessage = null;
            await RefreshVodAsync(Section);
            return;
        }
        await RefreshCatalogAsync();
        if (_online) await DownloadGuideAsync(force: true);
    }

    private async Task RefreshCatalogAsync()
    {
        if (_refreshing) return;
        _refreshing = true;
        IsRefreshing = true;
        var hadCatalog = _catalog.Channels.Count > 0;
        if (!hadCatalog)
        {
            IsLoadingCategories = true;
            CategoriesMessage = null;
        }
        ListStatus = "Atualizando a lista…";

        try
        {
            var progress = new Progress<CatalogProgress>(p => ListStatus = p.CategoriesTotal > 0
                ? $"Baixando categoria {p.CategoriesDone} de {p.CategoriesTotal}…"
                : $"Baixando a lista… {p.Bytes / 1048576.0:0.0} MB");
            using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(3));
            var clock = Stopwatch.StartNew();
            var account = _account;
            var catalog = await Task.Run(() => CatalogLoader.LoadAsync(_client, account, progress, cts.Token));
            Log.Info($"Lista baixada: {catalog.Categories.Count} categorias, {catalog.Channels.Count} canais em {clock.ElapsedMilliseconds} ms");

            await ApplyCatalogAsync(catalog);
            ListStatus = $"Lista atualizada às {DateTime.Now:HH:mm}";
            _online = true;
            PlayLastChannelOnce();
            _ = StartGuideAsync();
            _ = Task.Run(async () =>
            {
                try { await _data.Catalog.SaveAsync(catalog); }
                catch (Exception e) { Log.Warn("Não consegui salvar a lista no disco", e); }
            });
        }
        catch (Exception e) when (e is XtreamException or OperationCanceledException)
        {
            var message = e is XtreamException xe ? xe.Message : "A lista demorou demais para chegar.";
            Log.Warn("Falha ao atualizar a lista", e);
            if (hadCatalog)
            {
                ListStatus = $"Não consegui atualizar ({message.TrimEnd('.')}). Mostrando a lista salva de {When(_catalog.FetchedAt)}.";
            }
            else
            {
                CategoriesMessage = message;
                ListStatus = null;
            }
        }
        finally
        {
            _refreshing = false;
            IsRefreshing = false;
            IsLoadingCategories = false;
        }
    }

    /// <summary>Swaps in a new catalog without losing the selection, favorites or what is playing.</summary>
    private async Task ApplyCatalogAsync(Catalog catalog)
    {
        if (_items.Count > 0 && catalog.Fingerprint == _catalog.Fingerprint)
        {
            // Same channels as on screen (the usual case right after opening with the saved list):
            // keep the lists as they are, so the scroll position and selection are not disturbed.
            _catalog = catalog;
            Log.Info("A lista nova é igual à da tela; nada a remontar");
            return;
        }

        var clock = Stopwatch.StartNew();
        var favorites = _profile.Favorites.ToHashSet();
        var items = await Task.Run(() =>
        {
            var map = new Dictionary<long, ChannelItem>(catalog.Channels.Count);
            foreach (var ch in catalog.Channels)
            {
                if (map.ContainsKey(ch.StreamId)) continue;
                map[ch.StreamId] = new ChannelItem(ch, catalog.CategoryName(ch.CategoryId))
                {
                    IsFavorite = favorites.Contains(ch.StreamId),
                };
            }
            return map;
        });

        _catalog = catalog;
        _items = items;

        if (NowPlaying is { } playing && items.TryGetValue(playing.Channel.StreamId, out var fresh))
        {
            fresh.IsPlaying = playing.IsPlaying;
            fresh.IsLive = playing.IsLive;
            NowPlaying = fresh;
        }

        RebuildLiveCategories();
        Log.Info($"Lista montada na tela em {clock.ElapsedMilliseconds} ms ({catalog.Channels.Count} canais)");
        RaiseCatalogChanged(AppSection.Live);
    }

    /// <summary>The side list of categories, without the hidden ones, keeping the open category when it is still there.</summary>
    private void RebuildLiveCategories()
    {
        var keep = SelectedCategory?.Id ?? _profile.LastCategoryId;
        var hidden = _hiddenLive;
        Categories.Clear();
        Categories.Add(Favorites);
        Categories.Add(Recents);
        foreach (var c in _catalog.VisibleCategories)
        {
            if (hidden.Contains(c.Id)) continue;
            Categories.Add(new CategoryItem(c.Id, c.Name) { Count = _catalog.CountIn(c.Id) });
        }
        Favorites.Count = CountExisting(_profile.Favorites);
        Recents.Count = CountExisting(_profile.Recents.Select(r => r.Id));
        HiddenLiveCount = _catalog.VisibleCategories.Count(c => hidden.Contains(c.Id));

        var pick = Categories.FirstOrDefault(c => c.Id == keep)
                   ?? Categories.FirstOrDefault(c => !c.IsSpecial)
                   ?? Favorites;
        if (ReferenceEquals(pick, SelectedCategory)) RefreshChannelList();
        else SelectedCategory = pick;
    }

    private int CountExisting(IEnumerable<long> ids) => ids.Count(_items.ContainsKey);

    // ---- Categories and channel list ------------------------------------------------------------

    public ObservableCollection<CategoryItem> Categories { get; } = [];
    public CategoryItem Favorites { get; }
    public CategoryItem Recents { get; }

    [ObservableProperty]
    private CategoryItem? _selectedCategory;

    [ObservableProperty]
    private IReadOnlyList<ChannelItem> _channels = [];

    [ObservableProperty]
    private ChannelItem? _selectedChannel;

    [ObservableProperty]
    private string? _channelsMessage;

    [ObservableProperty]
    private string _channelsTitle = "Canais";

    /// <summary>"128 canais", "12 resultados".</summary>
    [ObservableProperty]
    private string _channelsCount = "";

    /// <summary>Lists that mix categories (search, favorites, recents) show each channel's category.</summary>
    [ObservableProperty]
    private bool _showChannelCategory;

    partial void OnSelectedCategoryChanged(CategoryItem? value)
    {
        if (value is null) return;
        if (!value.IsSpecial)
        {
            _profile.LastCategoryId = value.Id;
            SaveProfileSoon();
        }
        if (SearchText.Length > 0)
        {
            // Picking a category ends the search.
            _searchTimer.Stop();
            _searchCts?.Cancel();
            _searchText = "";
            OnPropertyChanged(nameof(SearchText));
        }
        RefreshChannelList();
    }

    private void RefreshChannelList()
    {
        ChannelsMessage = null;
        if (SearchText.Trim().Length > 0)
        {
            _ = RunSearchAsync();
            return;
        }

        var category = SelectedCategory;
        if (category is null)
        {
            Channels = [];
            ChannelsTitle = "Canais";
            ChannelsCount = "";
            return;
        }

        List<ChannelItem> list;
        if (category == Favorites)
        {
            list = [.. _profile.Favorites.Select(id => _items.GetValueOrDefault(id)).OfType<ChannelItem>()];
            ShowChannelCategory = true;
            if (list.Count == 0) ChannelsMessage = "Nenhum favorito ainda. Clique na estrela de um canal para guardar ele aqui.";
        }
        else if (category == Recents)
        {
            list = [.. _profile.Recents.Select(r => _items.GetValueOrDefault(r.Id)).OfType<ChannelItem>()];
            ShowChannelCategory = true;
            if (list.Count == 0) ChannelsMessage = "Os canais que você assistir vão aparecer aqui.";
        }
        else
        {
            list = [.. _catalog.InCategory(category.Id).Select(c => _items.GetValueOrDefault(c.StreamId)).OfType<ChannelItem>()];
            ShowChannelCategory = false;
            if (list.Count == 0) ChannelsMessage = "Nenhum canal nesta categoria.";
        }

        Channels = list;
        ChannelsTitle = category.Name;
        ChannelsCount = list.Count == 1 ? "1 canal" : string.Format(PtBr, "{0:N0} canais", list.Count);
        SelectedChannel = list.FirstOrDefault(i => i.IsPlaying);
    }

    // ---- Search --------------------------------------------------------------------------------

    [ObservableProperty]
    private string _searchText = "";

    /// <summary>The list is showing search results.</summary>
    public bool IsSearching => SearchText.Trim().Length > 0;

    partial void OnSearchTextChanged(string value)
    {
        OnPropertyChanged(nameof(IsSearching));
        _searchTimer.Stop();
        _searchTimer.Start();
    }

    [RelayCommand]
    private void ClearSearch() => SearchText = "";

    private async Task RunSearchAsync()
    {
        if (IsVodSection)
        {
            await RunVodSearchAsync();
            return;
        }
        _searchCts?.Cancel();
        var cts = _searchCts = new CancellationTokenSource();
        var text = SearchText.Trim();
        if (text.Length == 0)
        {
            RefreshChannelList();
            return;
        }

        var catalog = _catalog;
        var hidden = _hiddenLive.ToHashSet();
        var results = await Task.Run(() => catalog.Search(text, MaxSearchResults, hidden));
        if (cts.IsCancellationRequested || text != SearchText.Trim()) return;

        var list = results.Select(c => _items.GetValueOrDefault(c.StreamId)).OfType<ChannelItem>().ToList();
        Channels = list;
        ShowChannelCategory = true;
        ChannelsTitle = "Busca";
        ChannelsCount = list.Count >= MaxSearchResults ? $"{MaxSearchResults}+ resultados"
            : list.Count == 1 ? "1 resultado"
            : $"{list.Count} resultados";
        ChannelsMessage = list.Count == 0 ? $"Nenhum canal com “{text}”." : null;
        SelectedChannel = list.FirstOrDefault(i => i.IsPlaying);
    }

    // ---- Favorites -----------------------------------------------------------------------------

    /// <summary>Star on a row (with the row's channel) or in the player bar (no parameter: the channel on air).</summary>
    [RelayCommand]
    private void ToggleFavorite(ChannelItem? item)
    {
        item ??= NowPlaying;
        if (item is null) return;

        var isFavorite = _profile.ToggleFavorite(item.Channel.StreamId);
        item.IsFavorite = isFavorite;
        Favorites.Count = CountExisting(_profile.Favorites);
        SaveProfileSoon();
        Log.Info($"{(isFavorite ? "Favoritou" : "Tirou dos favoritos")}: {item.Name}");
        if (IsFullScreen) ShowOsd(isFavorite ? $"★ {item.Name} nos favoritos" : $"{item.Name} fora dos favoritos");

        if (SelectedCategory == Favorites && !IsSearching) RefreshChannelList();
    }

    // ---- Profile -------------------------------------------------------------------------------

    private void SaveProfileSoon()
    {
        _profileSaveTimer.Stop();
        _profileSaveTimer.Start();
    }

    /// <summary>Writes pending profile changes now (also used when closing or signing out).</summary>
    public void FlushProfile()
    {
        SaveVodProgress(); // closing the app in the middle of a movie keeps where it was
        _profileSaveTimer.Stop();
        var snapshot = ProfileStore.Snapshot(_profile);
        try
        {
            _data.Profile.Write(snapshot);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Warn("Não consegui salvar o perfil", e);
        }
    }

    [RelayCommand]
    private async Task LogoutAsync()
    {
        await StopVodAsync();
        StopPlayerTimers();
        StopGuide();
        StopSettings();
        _player.StateChanged -= OnPlayerState;
        FlushProfile();
        IsFullScreen = false;
        await _player.StopAsync();
        LogoutRequested?.Invoke();
    }

    private static string When(DateTimeOffset at)
    {
        var local = at.ToLocalTime();
        return local.Date == DateTime.Today
            ? $"hoje às {local:HH:mm}"
            : local.ToString("dd/MM 'às' HH:mm", PtBr);
    }
}
