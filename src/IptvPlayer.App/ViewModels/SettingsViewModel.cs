using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using IptvPlayer.App.Services;
using IptvPlayer.Core;
using IptvPlayer.Core.Epg;
using IptvPlayer.Core.Library;
using IptvPlayer.Core.Settings;

namespace IptvPlayer.App.ViewModels;

/// <summary>
/// The Configurações window. Every change applies at once (there is no "Salvar"): app-wide choices go to
/// configuracoes.json, the ones of the account (hidden categories, guide correction) to its profile.
/// </summary>
public sealed partial class SettingsViewModel : ObservableObject, IDisposable
{
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    private readonly BrowserViewModel _browser;
    private readonly SettingsService _settings;
    private readonly UpdateService _updates;
    private List<CategoryToggle> _allCategoryRows = [];
    private AppSection _categorySection;
    private bool _disposed;

    public SettingsViewModel(BrowserViewModel browser, SettingsPage page, AppSection categorySection)
    {
        _browser = browser;
        _settings = browser.Env.Settings;
        _updates = browser.Env.Updates;
        var s = _settings.Current;

        Pages =
        [
            new(SettingsPage.Reproducao, "Reprodução", ""),
            new(SettingsPage.Guia, "Guia", ""),
            new(SettingsPage.Categorias, "Categorias", ""),
            new(SettingsPage.Conta, "Conta", ""),
            new(SettingsPage.Dados, "Dados e histórico", ""),
            new(SettingsPage.Atalhos, "Atalhos", ""),
            new(SettingsPage.Sobre, "Sobre", ""),
        ];
        _selectedPage = Pages.First(p => p.Page == page);

        Buffer = new ChoiceGroup("buffer", [("1 s", 1000), ("2 s", 2000), ("5 s", 5000), ("10 s", 10000)],
            s.BufferMs, v => Change(x => x.BufferMs = (int)v));
        Decoding = new ChoiceGroup("decodificacao", [("Placa de vídeo", true), ("Processador", false)],
            s.HardwareDecoding, v => Change(x => x.HardwareDecoding = (bool)v));
        SoundOutput = new ChoiceGroup("som", [("DirectSound", AppSettings.DirectSound), ("Padrão do Windows", AppSettings.WindowsAudio)],
            s.AudioOutput, v => Change(x => x.AudioOutput = (string)v));
        AudioLanguage = new ChoiceGroup("audio", [("Padrão", ""), ("Português", "pt"), ("Inglês", "en")],
            s.AudioLanguage, v => Change(x => x.AudioLanguage = (string)v));
        Subtitles = new ChoiceGroup("legendas", [("Padrão", ""), ("Desligadas", AppSettings.SubtitlesOff), ("Português", "pt"), ("Inglês", "en")],
            s.SubtitleLanguage, v => Change(x => x.SubtitleLanguage = (string)v));

        _categorySection = categorySection;
        CategorySection = new ChoiceGroup("secao", [("Ao vivo", AppSection.Live), ("Filmes", AppSection.Movies), ("Séries", AppSection.Series)],
            categorySection, v =>
            {
                _categorySection = (AppSection)v;
                _ = LoadCategoryRowsAsync();
            });

        Logout = new TwoStepAction("Sair da conta", "Clique de novo para sair", async () =>
        {
            CloseRequested?.Invoke();
            await _browser.LogoutCommand.ExecuteAsync(null);
        });
        ClearRecents = new TwoStepAction("Apagar", "Clique de novo para apagar", () =>
        {
            _browser.ClearRecents();
            OnPropertyChanged(nameof(RecentsText));
            return Task.CompletedTask;
        });
        ClearProgress = new TwoStepAction("Apagar", "Clique de novo para apagar", () =>
        {
            _browser.ClearVodProgress();
            OnPropertyChanged(nameof(ProgressText));
            return Task.CompletedTask;
        });

        _settings.Changed += OnSettingsChanged;
        _updates.Changed += OnUpdatesChanged;
        _browser.PropertyChanged += OnBrowserChanged;
        _browser.CatalogChanged += OnCatalogChanged;

        _ = LoadCategoryRowsAsync();
        _ = RefreshSizesAsync();
    }

    /// <summary>Asks the window to close (before signing out, for example).</summary>
    public event Action? CloseRequested;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _settings.Changed -= OnSettingsChanged;
        _updates.Changed -= OnUpdatesChanged;
        _browser.PropertyChanged -= OnBrowserChanged;
        _browser.CatalogChanged -= OnCatalogChanged;
        Logout.Disarm();
        ClearRecents.Disarm();
        ClearProgress.Disarm();
    }

    private void Change(Action<AppSettings> change) => _settings.Update(change);

    private void OnSettingsChanged()
    {
        var s = _settings.Current;
        Buffer.Select(s.BufferMs);
        Decoding.Select(s.HardwareDecoding);
        SoundOutput.Select(s.AudioOutput);
        AudioLanguage.Select(s.AudioLanguage);
        Subtitles.Select(s.SubtitleLanguage);
        OnPropertyChanged(nameof(AutoNextEpisode));
        OnPropertyChanged(nameof(PlayLastChannelOnStart));
        OnPropertyChanged(nameof(CheckForUpdates));
        OnPropertyChanged(nameof(SoundOutputNote));
    }

    private void OnBrowserChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(BrowserViewModel.ProgrammeTitle):
            case nameof(BrowserViewModel.ProgrammeTime):
            case nameof(BrowserViewModel.ProgrammeMessage):
            case nameof(BrowserViewModel.NowPlaying):
                OnPropertyChanged(nameof(GuidePreview));
                break;
            case nameof(BrowserViewModel.GuideStatus):
            case nameof(BrowserViewModel.IsGuideBusy):
                OnPropertyChanged(nameof(GuideSummary));
                OnPropertyChanged(nameof(CanDownloadGuide));
                break;
        }
    }

    // ---- Pages ------------------------------------------------------------------------------------

    public IReadOnlyList<SettingsNavItem> Pages { get; }

    [ObservableProperty]
    private SettingsNavItem _selectedPage;

    public SettingsPage Page => SelectedPage.Page;

    partial void OnSelectedPageChanged(SettingsNavItem value)
    {
        OnPropertyChanged(nameof(Page));
        switch (value.Page)
        {
            case SettingsPage.Dados:
                _ = RefreshSizesAsync();
                OnPropertyChanged(nameof(RecentsText));
                OnPropertyChanged(nameof(ProgressText));
                break;
            case SettingsPage.Conta:
                OnPropertyChanged(nameof(AccountStatus));
                OnPropertyChanged(nameof(Expires));
                OnPropertyChanged(nameof(Screens));
                OnPropertyChanged(nameof(Formats));
                OnPropertyChanged(nameof(ListInfo));
                break;
            case SettingsPage.Categorias:
                _ = LoadCategoryRowsAsync();
                break;
        }
    }

    /// <summary>A list came in while the window is open (the "Baixar a lista agora" button, or a refresh behind it).</summary>
    private void OnCatalogChanged(AppSection section)
    {
        if (section == _categorySection) _ = LoadCategoryRowsAsync();
    }

    public void ShowPage(SettingsPage page) => SelectedPage = Pages.First(p => p.Page == page);

    // ---- Reprodução -----------------------------------------------------------------------------

    public ChoiceGroup Buffer { get; }
    public ChoiceGroup Decoding { get; }
    public ChoiceGroup SoundOutput { get; }
    public ChoiceGroup AudioLanguage { get; }
    public ChoiceGroup Subtitles { get; }

    /// <summary>The sound output only changes when VLC starts, so a new choice waits for the next opening.</summary>
    public string? SoundOutputNote => _settings.Current.AudioOutput != _settings.AtStartup.AudioOutput
        ? "Vale a partir da próxima vez que o app abrir."
        : null;

    public bool AutoNextEpisode
    {
        get => _settings.Current.AutoNextEpisode;
        set => Change(s => s.AutoNextEpisode = value);
    }

    public bool PlayLastChannelOnStart
    {
        get => _settings.Current.PlayLastChannelOnStart;
        set => Change(s => s.PlayLastChannelOnStart = value);
    }

    // ---- Guia -------------------------------------------------------------------------------------

    public string GuideShiftText => EpgText.Shift(_browser.GuideShiftMinutes);
    public bool HasGuideShift => _browser.GuideShiftMinutes != 0;

    /// <summary>What is on the channel open now, with the correction, so the user can compare with the picture.</summary>
    public string GuidePreview => _browser.NowPlaying is not { } channel
        ? "Abra um canal ao vivo e volte aqui: o programa de agora aparece nesta linha, já com o ajuste."
        : _browser.ProgrammeTitle is { } title
            ? $"Agora em {channel.Name}: {_browser.ProgrammeTime} · {title}"
            : $"{channel.Name}: {_browser.ProgrammeMessage ?? "sem programação neste horário."}";

    public string GuideSummary => _browser.IsGuideBusy ? _browser.GuideStatus ?? "Baixando o guia…" : _browser.GuideSummary;

    public bool CanDownloadGuide => !_browser.IsGuideBusy;

    [RelayCommand]
    private void ShiftEarlier() => SetShift(_browser.GuideShiftMinutes - 30);

    [RelayCommand]
    private void ShiftLater() => SetShift(_browser.GuideShiftMinutes + 30);

    [RelayCommand]
    private void ResetShift() => SetShift(0);

    private void SetShift(int minutes)
    {
        _browser.SetGuideShift(minutes);
        OnPropertyChanged(nameof(GuideShiftText));
        OnPropertyChanged(nameof(HasGuideShift));
        OnPropertyChanged(nameof(GuidePreview));
    }

    [RelayCommand]
    private async Task DownloadGuideAsync()
    {
        var task = _browser.DownloadGuideNowAsync();
        OnPropertyChanged(nameof(GuideSummary));
        OnPropertyChanged(nameof(CanDownloadGuide));
        await task;
        OnPropertyChanged(nameof(GuideSummary));
        OnPropertyChanged(nameof(CanDownloadGuide));
    }

    // ---- Categorias -------------------------------------------------------------------------------

    public ChoiceGroup CategorySection { get; }

    [ObservableProperty]
    private string _categoryFilter = "";

    [ObservableProperty]
    private IReadOnlyList<CategoryToggle> _categoryRows = [];

    [ObservableProperty]
    private string _categorySummary = "";

    /// <summary>Why the list is empty ("Abra a aba Filmes…"), or null.</summary>
    [ObservableProperty]
    private string? _categoriesEmptyText;

    [ObservableProperty]
    private bool _canDownloadCategories;

    [ObservableProperty]
    private bool _isDownloadingCategories;

    partial void OnCategoryFilterChanged(string value) => ApplyCategoryFilter();

    public AppSection CategorySectionValue => _categorySection;

    private async Task LoadCategoryRowsAsync()
    {
        var section = _categorySection;
        await _browser.LoadCategoriesAsync(section);
        if (section != _categorySection || _disposed) return;

        var choices = _browser.CategoryChoices(section);
        var (one, many) = section switch
        {
            AppSection.Live => ("canal", "canais"),
            AppSection.Movies => ("filme", "filmes"),
            _ => ("série", "séries"),
        };
        _allCategoryRows = choices
            .Select(c => new CategoryToggle(c, !_browser.IsCategoryHidden(section, c.Id),
                c.Count == 1 ? $"1 {one}" : string.Format(PtBr, "{0:N0} {1}", c.Count, many), OnCategoryToggled))
            .ToList();

        var downloading = _browser.IsDownloading(section);
        CategoriesEmptyText = choices.Count > 0 ? null
            : downloading ? "Baixando a lista…"
            : section switch
            {
                AppSection.Live => "A lista de canais ainda não chegou.",
                AppSection.Movies => "A lista de filmes ainda não foi baixada neste computador.",
                _ => "A lista de séries ainda não foi baixada neste computador.",
            };
        CanDownloadCategories = choices.Count == 0 && !downloading;
        ApplyCategoryFilter();
    }

    private void OnCategoryToggled(CategoryToggle row)
    {
        _browser.SetCategoriesHidden(_categorySection, [row.Id], hidden: !row.IsShown);
        UpdateCategorySummary();
    }

    [RelayCommand]
    private void ShowAllCategories() => SetAllShown(true);

    [RelayCommand]
    private void HideAllCategories() => SetAllShown(false);

    /// <summary>Acts on the categories in the filter: type "xxx" and hide them all in one go.</summary>
    private void SetAllShown(bool shown)
    {
        var rows = CategoryRows.Where(r => r.IsShown != shown).ToList();
        if (rows.Count == 0) return;
        foreach (var row in rows) row.SetQuietly(shown);
        _browser.SetCategoriesHidden(_categorySection, rows.Select(r => r.Id), hidden: !shown);
        UpdateCategorySummary();
    }

    [RelayCommand]
    private async Task DownloadCategoriesAsync()
    {
        var section = _categorySection;
        IsDownloadingCategories = true;
        CanDownloadCategories = false;
        CategoriesEmptyText = "Baixando a lista…";
        try
        {
            await _browser.DownloadCategoriesAsync(section);
        }
        finally
        {
            IsDownloadingCategories = false;
        }
        if (section == _categorySection) await LoadCategoryRowsAsync();
    }

    private void ApplyCategoryFilter()
    {
        var filter = TextSearch.Normalize(CategoryFilter);
        CategoryRows = filter.Length == 0
            ? _allCategoryRows
            : _allCategoryRows.Where(r => TextSearch.Normalize(r.Name).Contains(filter, StringComparison.Ordinal)).ToList();
        UpdateCategorySummary();
    }

    private void UpdateCategorySummary()
    {
        if (_allCategoryRows.Count == 0)
        {
            CategorySummary = "";
            return;
        }
        var hidden = _allCategoryRows.Count(r => !r.IsShown);
        var text = $"{Plural(_allCategoryRows.Count, "categoria", "categorias")} · " +
                   (hidden == 0 ? "nenhuma escondida" : Plural(hidden, "escondida", "escondidas"));
        if (CategoryFilter.Trim().Length > 0) text += $" · {Plural(CategoryRows.Count, "no filtro", "no filtro")}";
        CategorySummary = text;
    }

    // ---- Conta ------------------------------------------------------------------------------------

    public string Server => _browser.Login.Server;
    public string Username => _browser.Login.Username;

    public string AccountStatus => _browser.AccountInfo switch
    {
        null => "Não confirmada agora (o servidor não respondeu ao abrir)",
        { IsActive: true, IsTrial: true } => "Ativa (teste)",
        { IsActive: true } => "Ativa",
        var info => info.Status,
    };

    public string Expires
    {
        get
        {
            if (_browser.AccountInfo?.ExpiresAt is not { } at) return _browser.AccountInfo is null ? "—" : "Sem data de vencimento";
            var days = (int)Math.Floor((at.ToLocalTime().Date - DateTime.Today).TotalDays);
            var date = at.ToLocalTime().ToString("dd/MM/yyyy", PtBr);
            return days switch
            {
                < 0 => $"{date} (venceu)",
                0 => $"{date} (vence hoje)",
                1 => $"{date} (falta 1 dia)",
                _ => $"{date} (faltam {days} dias)",
            };
        }
    }

    public string Screens => _browser.AccountInfo is { MaxConnections: { } max } info
        ? info.ActiveConnections is { } active ? $"{Plural(max, "tela", "telas")} · {active} em uso agora" : Plural(max, "tela", "telas")
        : "—";

    public string Formats => _browser.AccountInfo is { AllowedOutputFormats.Count: > 0 } info
        ? string.Join(", ", info.AllowedOutputFormats)
        : "—";

    public string ListInfo => _browser.ChannelCount == 0
        ? "A lista de canais ainda não chegou."
        : $"{_browser.ChannelCount.ToString("N0", PtBr)} canais · {_browser.ListStatus}";

    public TwoStepAction Logout { get; }

    // ---- Dados e histórico ------------------------------------------------------------------------

    [ObservableProperty]
    private string _postersSize = "…";

    [ObservableProperty]
    private string _logosSize = "…";

    [ObservableProperty]
    private bool _isClearingImages;

    public string RecentsText => _browser.RecentsCount == 0
        ? "Nenhum canal na lista agora."
        : $"{Plural(_browser.RecentsCount, "canal", "canais")} na lista agora.";

    public string ProgressText => _browser.WatchingCount == 0
        ? "Nada guardado agora."
        : $"{Plural(_browser.WatchingCount, "filme ou episódio", "filmes e episódios")} com o ponto onde parou.";

    public TwoStepAction ClearRecents { get; }
    public TwoStepAction ClearProgress { get; }

    public string DataFolder => _browser.Env.Paths.Root;

    private async Task RefreshSizesAsync()
    {
        var posters = LogoCache.Posters;
        var logos = LogoCache.Current;
        var (p, l) = await Task.Run(() => (posters?.DiskBytes() ?? 0, logos?.DiskBytes() ?? 0));
        PostersSize = Size(p);
        LogosSize = Size(l);
    }

    [RelayCommand]
    private async Task ClearPostersAsync()
    {
        if (LogoCache.Posters is not { } cache) return;
        IsClearingImages = true;
        await Task.Run(cache.ClearDisk);
        IsClearingImages = false;
        await RefreshSizesAsync();
    }

    [RelayCommand]
    private async Task ClearLogosAsync()
    {
        if (LogoCache.Current is not { } cache) return;
        IsClearingImages = true;
        await Task.Run(cache.ClearDisk);
        IsClearingImages = false;
        await RefreshSizesAsync();
    }

    [RelayCommand]
    private void OpenLogs()
    {
        if (Log.Directory is { } dir) Shell.OpenFolder(dir);
    }

    [RelayCommand]
    private void OpenDataFolder() => Shell.OpenFolder(DataFolder);

    // ---- Atalhos ----------------------------------------------------------------------------------

    public IReadOnlyList<ShortcutRow> Shortcuts { get; } =
    [
        new(["Ctrl+F"], "Buscar canal, filme ou série"),
        new(["↑", "↓"], "Canal anterior e próximo", "Ao vivo"),
        new(["F", "F11"], "Tela cheia", "Ao vivo"),
        new(["Clique duplo"], "Tela cheia, no vídeo", "Ao vivo"),
        new(["M"], "Tirar ou voltar o som"),
        new(["+", "−"], "Volume"),
        new(["Espaço", "K"], "Pausar ou continuar", "Filmes e séries"),
        new(["←", "→"], "Voltar ou avançar 10 segundos", "Filmes e séries"),
        new(["↑", "↓"], "Volume", "Filmes e séries"),
        new(["N"], "Próximo episódio", "Séries"),
        new(["Esc"], "Voltar, ou sair da tela cheia"),
        new(["Ctrl+,"], "Abrir as configurações"),
    ];

    // ---- Sobre ------------------------------------------------------------------------------------

    public string VersionText => $"Versão {_updates.CurrentText}";

    public string UpdateStatus => _updates.StatusText;

    public bool HasUpdate => _updates.Available is not null;

    public string UpdateButtonText => _updates.Available is { } a
        ? $"Baixar a versão {UpdateVersion.Text(a.Version)}"
        : "Procurar agora";

    public bool CanUseUpdateButton => HasUpdate || (_updates.IsEnabled && _updates.State != UpdateState.Checking);

    public bool CheckForUpdates
    {
        get => _settings.Current.CheckForUpdates;
        set => Change(s => s.CheckForUpdates = value);
    }

    private void OnUpdatesChanged()
    {
        OnPropertyChanged(nameof(UpdateStatus));
        OnPropertyChanged(nameof(HasUpdate));
        OnPropertyChanged(nameof(UpdateButtonText));
        OnPropertyChanged(nameof(CanUseUpdateButton));
    }

    [RelayCommand]
    private async Task UpdateButtonAsync()
    {
        if (_updates.Available is { } release)
        {
            Shell.OpenUrl(release.PageUrl);
            return;
        }
        await _updates.CheckNowAsync();
    }

    [RelayCommand]
    private void OpenProject() => Shell.OpenUrl(ReleaseCheck.ProjectUrl);

    [RelayCommand]
    private void OpenIssues() => Shell.OpenUrl(ReleaseCheck.ProjectUrl + "/issues/new/choose");

    /// <summary>The licenses that go with the program (next to it once installed), or the same file on GitHub.</summary>
    [RelayCommand]
    private void OpenLicenses()
    {
        var local = Path.Combine(AppContext.BaseDirectory, "THIRD-PARTY-NOTICES.md");
        if (File.Exists(local)) Shell.OpenTextFile(local);
        else Shell.OpenUrl(ReleaseCheck.ProjectUrl + "/blob/main/THIRD-PARTY-NOTICES.md");
    }

    // ---- Texts ------------------------------------------------------------------------------------

    private static string Plural(int n, string one, string many) =>
        n == 1 ? $"1 {one}" : $"{n.ToString("N0", PtBr)} {many}";

    private static string Size(long bytes) => bytes switch
    {
        <= 0 => "Vazio",
        < 1024 * 1024 => $"{Math.Max(1, bytes / 1024)} KB",
        < 1024L * 1024 * 1024 => string.Format(PtBr, "{0:0} MB", bytes / 1048576.0),
        _ => string.Format(PtBr, "{0:0.0} GB", bytes / 1073741824.0),
    };
}
