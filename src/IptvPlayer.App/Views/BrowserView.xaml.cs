using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using IptvPlayer.App.Services;
using IptvPlayer.App.ViewModels;
using IptvPlayer.Core;
using IptvPlayer.Core.Epg;
using IptvPlayer.Core.Settings;
using IptvPlayer.Core.Vod;

namespace IptvPlayer.App.Views;

public partial class BrowserView : UserControl
{
    private const int GwlExStyle = -20;
    private const int WsExNoActivate = 0x08000000;

    /// <summary>The video is 16:9 up to the point where what is on and the schedule below would get too short.</summary>
    private const double MinInfoHeight = 250;

    private readonly DispatcherTimer _hideControls = new() { Interval = TimeSpan.FromSeconds(3) };
    private BrowserViewModel? _vm;
    private Window? _window;
    private Point _lastMouse;

    public BrowserView()
    {
        InitializeComponent();
        // The VLC surface only exists once the video control is loaded, so the player is attached
        // here and not through a binding (a binding can run before the surface exists).
        Video.Loaded += (_, _) => Attach();
        DataContextChanged += (_, _) => Attach();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        Overlay.Loaded += (_, _) => PrepareOverlayWindow();
        _hideControls.Tick += (_, _) => HideControls();

        // The time bar jumps to the clicked point by itself and marks the click as handled, so these
        // listen to handled clicks too.
        SeekBar.AddHandler(PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler(OnSeekStart), handledEventsToo: true);
        SeekBar.AddHandler(PreviewMouseLeftButtonUpEvent, new MouseButtonEventHandler(OnSeekEnd), handledEventsToo: true);
        SeekBar.ValueChanged += OnSeekBarValueChanged;
        SearchBox.GotKeyboardFocus += OnSearchFocus;
    }

    /// <summary>The window drawn over the video (null until it exists). Used by the self-test.</summary>
    public Window? OverlayWindow => Window.GetWindow(Overlay) is { } w && !ReferenceEquals(w, _window) ? w : null;

    public bool IsFullScreenBarVisible => ControlsBar.Visibility == Visibility.Visible;

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _window = Window.GetWindow(this);
        if (_window is not null) _window.PreviewKeyDown += OnWindowKeyDown;
        UpdateVideoSize();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_window is not null) _window.PreviewKeyDown -= OnWindowKeyDown;
        _hideControls.Stop();
        Detach();
    }

    private void Attach()
    {
        if (!Video.IsLoaded || DataContext is not BrowserViewModel vm || ReferenceEquals(vm, _vm)) return;
        _vm = vm;
        Video.MediaPlayer = vm.MediaPlayer;
        vm.DetachVideo += Detach;
        vm.PropertyChanged += OnViewModelChanged;
        vm.SettingsRequested += OnSettingsRequested;
        Log.Info($"Área de vídeo ligada ao player (superfície {(vm.MediaPlayer.Hwnd != IntPtr.Zero ? "ok" : "AUSENTE")})");
    }

    /// <summary>Lets go of the player before it is disposed, or before this screen goes away.</summary>
    private void Detach()
    {
        if (_vm is null) return;
        _vm.DetachVideo -= Detach;
        _vm.PropertyChanged -= OnViewModelChanged;
        _vm.SettingsRequested -= OnSettingsRequested;
        _settingsWindow?.Close();
        if (_vm.IsFullScreen) (_window as MainWindow)?.SetFullScreen(false);
        if (!_vm.IsPlayerShutDown) Video.MediaPlayer = null;
        _vm = null;
    }

    /// <summary>
    /// The layer over the video is a separate window. Clicking it must not take the keyboard away from
    /// the main window (arrows, Esc, F), so it is made a window that never activates.
    /// </summary>
    private void PrepareOverlayWindow()
    {
        if (OverlayWindow is not { } overlayWindow) return;
        overlayWindow.ShowActivated = false;
        var hwnd = new WindowInteropHelper(overlayWindow).EnsureHandle();
        var style = GetWindowLong(hwnd, GwlExStyle);
        if ((style & WsExNoActivate) == 0) SetWindowLong(hwnd, GwlExStyle, style | WsExNoActivate);
        Log.Info("Camada sobre o vídeo pronta (não rouba o teclado)");
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(BrowserViewModel.Channels):
                // A new list (category, search, favorites) starts at the top, or at the channel on air.
                Dispatcher.BeginInvoke(ShowStartOfChannelList, DispatcherPriority.Loaded);
                break;

            case nameof(BrowserViewModel.ScheduleRows):
                TodayButton.IsChecked = true;
                Dispatcher.BeginInvoke(ScrollScheduleToNow, DispatcherPriority.Loaded);
                break;

            case nameof(BrowserViewModel.IsFullScreen) when _vm is not null:
                (_window as MainWindow)?.SetFullScreen(_vm.IsFullScreen);
                UpdateVideoSize();
                if (_vm.IsFullScreen || _vm.IsVodPlaying)
                {
                    ShowFullScreenControls();
                }
                else
                {
                    ControlsBar.Visibility = Visibility.Collapsed;
                    Overlay.Cursor = null;
                    VideoArea.Cursor = null;
                }
                break;

            case nameof(BrowserViewModel.IsVodPlaying) when _vm is not null:
                UpdateVideoSize();
                if (_vm.IsVodPlaying)
                {
                    ShowFullScreenControls();
                }
                else
                {
                    ControlsBar.Visibility = Visibility.Collapsed;
                    Overlay.Cursor = null;
                    VideoArea.Cursor = null;
                }
                break;

            // Paused, or counting down to the next episode: the bar stays up (HideControls checks it).
            case nameof(BrowserViewModel.IsPaused) when _vm is { IsVodPlaying: true }:
            case nameof(BrowserViewModel.UpNextText) when _vm is { IsVodPlaying: true, UpNextText: not null }:
                ShowFullScreenControls();
                break;
        }
    }

    // ---- Video size ----------------------------------------------------------------------------

    private void OnPlayerColumnSizeChanged(object sender, SizeChangedEventArgs e) => UpdateVideoSize();

    private void UpdateVideoSize()
    {
        // Full screen, and movies and episodes: the picture takes the whole area.
        if (_vm is { IsFullScreen: true } or { IsVodPlaying: true })
        {
            VideoRow.Height = new GridLength(1, GridUnitType.Star);
            InfoRow.Height = new GridLength(0);
            return;
        }
        var width = PlayerColumn.ActualWidth - 44; // the card's side margins
        var height = PlayerColumn.ActualHeight;
        if (width <= 0 || height <= 0) return;
        const double top = 20;
        var video = Math.Max(180, Math.Min(width * 9 / 16, height - MinInfoHeight - top));
        VideoRow.Height = new GridLength(video + top);
        InfoRow.Height = new GridLength(1, GridUnitType.Star);
    }

    // ---- Mouse over the video ------------------------------------------------------------------

    private void OnOverlayMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2 && _vm is not null && !ControlsBar.IsMouseOver)
        {
            _vm.ToggleFullScreenCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnVideoAreaMouseDown(object sender, MouseButtonEventArgs e)
    {
        // The same gesture on the "connecting" or "problem" screens, where there is no picture.
        if (e.ClickCount == 2 && _vm is not null)
        {
            _vm.ToggleFullScreenCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnOverlayMouseMove(object sender, MouseEventArgs e)
    {
        var position = e.GetPosition(Overlay);
        if ((position - _lastMouse).Length < 3) return; // WPF also raises MouseMove when nothing moved
        _lastMouse = position;
        ShowFullScreenControls();
    }

    /// <summary>Shows the controls over the video; they hide again after 3 s without the mouse.</summary>
    public void ShowFullScreenControls()
    {
        ControlsBar.Visibility = Visibility.Visible;
        Overlay.Cursor = null;
        VideoArea.Cursor = null;
        _hideControls.Stop();
        _hideControls.Start();
    }

    private void HideControls()
    {
        _hideControls.Stop();
        // Still using the bar, or a paused movie, or the countdown to the next episode on it.
        if (ControlsBar.IsMouseOver || _vm is { IsVodPlaying: true } and ({ IsPaused: true } or { UpNextText: not null }))
        {
            _hideControls.Start();
            return;
        }
        ControlsBar.Visibility = Visibility.Collapsed;
        if (_vm is not ({ IsFullScreen: true } or { IsVodPlaying: true })) return;
        Overlay.Cursor = Cursors.None;
        VideoArea.Cursor = Cursors.None;
    }

    // ---- Movies and episodes: the time bar -----------------------------------------------------

    private void OnSeekStart(object sender, MouseButtonEventArgs e)
    {
        if (_vm is { IsVodPlaying: true } vm) vm.IsSeeking = true;
    }

    private void OnSeekEnd(object sender, MouseButtonEventArgs e)
    {
        if (_vm is not { IsSeeking: true } vm) return;
        vm.IsSeeking = false;
        _ = vm.SeekToAsync((long)SeekBar.Value);
        ShowFullScreenControls();
    }

    /// <summary>While the bar is dragged, the clock shows where it would land.</summary>
    private void OnSeekBarValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_vm is { IsSeeking: true } vm) vm.VodPositionText = VodText.Clock((long)e.NewValue);
    }

    /// <summary>The search is for the lists: using it while a movie plays leaves the player (as the tabs do).</summary>
    private void OnSearchFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (_vm is { IsVodPlaying: true } vm) _ = vm.StopVodAsync();
    }

    // ---- Keyboard ------------------------------------------------------------------------------

    private void OnWindowKeyDown(object sender, KeyEventArgs e)
    {
        if (_vm is not { } vm) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var mods = Keyboard.Modifiers;
        var typing = Keyboard.FocusedElement is TextBox;

        if (vm.IsVodPlaying && !typing && mods == ModifierKeys.None && VodKey(vm, key))
        {
            e.Handled = true;
            ShowFullScreenControls();
            return;
        }
        if (vm.IsVodPage && !typing && key == Key.Escape && vm.Details is not null)
        {
            vm.CloseDetailsCommand.Execute(null);
            e.Handled = true;
            return;
        }

        switch (key)
        {
            case Key.OemComma when mods == ModifierKeys.Control:
                OpenSettings(SettingsPage.Reproducao);
                e.Handled = true;
                break;

            case Key.F when mods == ModifierKeys.Control:
                if (vm.IsFullScreen) vm.IsFullScreen = false;
                SearchBox.Focus();
                SearchBox.SelectAll();
                e.Handled = true;
                break;

            case Key.F11 when !vm.IsVodPage:
            case Key.F when mods == ModifierKeys.None && !typing && !vm.IsVodPage:
                vm.ToggleFullScreenCommand.Execute(null);
                e.Handled = true;
                break;

            case Key.Escape when vm.IsFullScreen:
                vm.IsFullScreen = false;
                e.Handled = true;
                break;

            case Key.M when mods == ModifierKeys.None && !typing:
                vm.ToggleMuteCommand.Execute(null);
                e.Handled = true;
                break;

            case Key.Add or Key.OemPlus when !typing:
                vm.VolumeUpCommand.Execute(null);
                e.Handled = true;
                break;

            case Key.Subtract or Key.OemMinus when !typing:
                vm.VolumeDownCommand.Execute(null);
                e.Handled = true;
                break;

            case Key.Up or Key.Down or Key.PageUp or Key.PageDown when !typing && mods == ModifierKeys.None && vm.IsLiveSection:
                // In the lists the arrows move the selection themselves (and the selection plays).
                var inList = ChannelList.IsKeyboardFocusWithin || CategoryList.IsKeyboardFocusWithin;
                if (vm.IsFullScreen || !inList)
                {
                    vm.ZapBy(key is Key.Down or Key.PageDown ? +1 : -1);
                    e.Handled = true;
                }
                break;
        }
    }

    /// <summary>The keys of a movie or episode on the player. False when the key is not one of them.</summary>
    private static bool VodKey(BrowserViewModel vm, Key key)
    {
        switch (key)
        {
            case Key.Space or Key.K or Key.MediaPlayPause:
                vm.TogglePauseCommand.Execute(null);
                return true;
            case Key.Left:
                _ = vm.SeekByAsync(-10);
                return true;
            case Key.Right:
                _ = vm.SeekByAsync(+10);
                return true;
            case Key.Up:
                vm.VolumeUpCommand.Execute(null);
                return true;
            case Key.Down:
                vm.VolumeDownCommand.Execute(null);
                return true;
            case Key.N or Key.MediaNextTrack when vm.HasNextEpisode:
                vm.NextEpisodeCommand.Execute(null);
                return true;
            case Key.Escape or Key.Back when !vm.IsFullScreen:
                vm.BackFromVodCommand.Execute(null);
                return true;
            default:
                return false;
        }
    }

    private void OnSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (_vm is not { } vm) return;
        switch (e.Key)
        {
            case Key.Escape:
                vm.SearchText = "";
                e.Handled = true;
                break;
            case Key.Enter when vm.IsVodSection:
                // Enter opens the first movie or series found.
                if (vm.VodItems.Count > 0) vm.OpenPosterCommand.Execute(vm.VodItems[0]);
                e.Handled = true;
                break;
            case Key.Down when vm.IsVodSection:
                break; // no channel list to go down to in the movies and series
            case Key.Enter when vm.Channels.Count > 0:
                // Enter plays the first result.
                vm.SelectedChannel = vm.Channels[0];
                vm.PlayChannelCommand.Execute(vm.Channels[0]);
                e.Handled = true;
                break;
            case Key.Down when vm.Channels.Count > 0:
                vm.SelectedChannel ??= vm.Channels[0];
                FocusSelectedChannel();
                e.Handled = true;
                break;
        }
    }

    private void ShowStartOfChannelList()
    {
        if (ChannelList.SelectedItem is { } selected)
        {
            ChannelList.ScrollIntoView(selected);
        }
        else if (ChannelList.Items.Count > 0)
        {
            ChannelList.ScrollIntoView(ChannelList.Items[0]);
        }
    }

    private void FocusSelectedChannel()
    {
        if (ChannelList.SelectedItem is null) return;
        ChannelList.ScrollIntoView(ChannelList.SelectedItem);
        ChannelList.UpdateLayout();
        if (ChannelList.ItemContainerGenerator.ContainerFromItem(ChannelList.SelectedItem) is ListBoxItem row) row.Focus();
    }

    // ---- Channel list --------------------------------------------------------------------------

    private void OnChannelDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source
            && ItemsControl.ContainerFromElement(ChannelList, source) is ListBoxItem { DataContext: ChannelItem item })
        {
            _vm?.PlayChannelCommand.Execute(item);
        }
    }

    private void OnChannelSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ChannelList.SelectedItem is { } item) ChannelList.ScrollIntoView(item);
    }

    private void OnChannelKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || ChannelList.SelectedItem is not ChannelItem item) return;
        _vm?.PlayChannelCommand.Execute(item);
        e.Handled = true;
    }

    // ---- Schedule ------------------------------------------------------------------------------

    /// <summary>Puts the programme on now at the top of the schedule, with the one before it for context.</summary>
    private void ScrollScheduleToNow()
    {
        if (_vm is null || _vm.ScheduleRows.Count == 0) return;
        var rows = _vm.ScheduleRows;
        var index = -1;
        for (var i = 0; i < rows.Count; i++)
        {
            if (rows[i].IsDay || rows[i].IsPast) continue;
            index = i;
            break;
        }
        if (index < 0) return;
        ScrollRowToTop(rows[Math.Max(0, index - 1)]);
    }

    private void OnDayClick(object sender, RoutedEventArgs e)
    {
        if (_vm is null || sender is not FrameworkElement { Tag: string tag }) return;
        if (tag == "0")
        {
            ScrollScheduleToNow();
            return;
        }
        var tomorrow = EpgText.LocalDay(DateTimeOffset.Now).AddDays(1);
        if (_vm.ScheduleRows.FirstOrDefault(r => r.IsDay && r.Day == tomorrow) is { } header) ScrollRowToTop(header);
    }

    private void ScrollRowToTop(ScheduleRow row)
    {
        if (FindDescendant<ScrollViewer>(ScheduleList) is not { } scroller) return;
        ScheduleList.UpdateLayout();
        if (ScheduleList.ItemContainerGenerator.ContainerFromItem(row) is not FrameworkElement container) return;
        var top = container.TransformToAncestor(scroller).Transform(new Point(0, 0)).Y;
        scroller.ScrollToVerticalOffset(scroller.VerticalOffset + top);
    }

    // ---- Account menu --------------------------------------------------------------------------

    /// <summary>The menu opened last (self-test).</summary>
    public ContextMenu? LastMenu { get; private set; }

    /// <summary>Opens the account menu as a click would (self-test).</summary>
    public void OpenAccountMenu() => OnAccountClick(AccountButton, new RoutedEventArgs());

    /// <summary>The refresh button, to show its tooltip (self-test).</summary>
    public FrameworkElement RefreshButtonForTest => RefreshButton;

    private void OnAccountClick(object sender, RoutedEventArgs e)
    {
        if (_vm is not { } vm || sender is not FrameworkElement anchor) return;
        var menu = NewMenu(anchor, PlacementMode.Bottom);
        menu.Items.Add(new MenuItem { Header = vm.AccountSummary, IsEnabled = false });
        if (vm.Env.Updates.Available is { } release)
        {
            var update = new MenuItem
            {
                Header = $"Baixar a versão nova ({UpdateVersion.Text(release.Version)})",
                Foreground = (Brush)Application.Current.Resources["SinalAccentSoftBrush"],
                FontWeight = FontWeights.SemiBold,
                ToolTip = release.PageUrl,
            };
            update.Click += (_, _) => Shell.OpenUrl(release.PageUrl);
            menu.Items.Add(update);
        }
        menu.Items.Add(new Separator());

        var settings = new MenuItem { Header = "Configurações", InputGestureText = "Ctrl+," };
        settings.Click += (_, _) => OpenSettings(SettingsPage.Reproducao);
        menu.Items.Add(settings);
        var keys = new MenuItem { Header = "Atalhos do teclado" };
        keys.Click += (_, _) => OpenSettings(SettingsPage.Atalhos);
        menu.Items.Add(keys);
        menu.Items.Add(new Separator());

        var logout = new MenuItem
        {
            Header = "Sair da conta",
            ToolTip = "Esquece o login salvo neste computador. Favoritos e últimos assistidos ficam guardados.",
        };
        logout.Click += (_, _) => vm.LogoutCommand.Execute(null);
        menu.Items.Add(logout);
        menu.Items.Add(new Separator());

        var project = new MenuItem { Header = "Página do projeto", ToolTip = ReleaseCheck.ProjectUrl };
        project.Click += (_, _) => Shell.OpenUrl(ReleaseCheck.ProjectUrl);
        menu.Items.Add(project);
        menu.Items.Add(new MenuItem { Header = $"Sinal IPTV Player {vm.Env.Updates.CurrentText}", IsEnabled = false });
        LastMenu = menu;
        menu.IsOpen = true;
    }

    // ---- Configurações -------------------------------------------------------------------------

    private SettingsWindow? _settingsWindow;

    /// <summary>The Configurações window open now (self-test).</summary>
    public SettingsWindow? SettingsWindowForTest => _settingsWindow;

    private void OnSettingsRequested(SettingsPage page, AppSection section) => OpenSettings(page, section);

    /// <summary>Opens Configurações over the main window; the channel keeps playing behind it.</summary>
    public void OpenSettings(SettingsPage page, AppSection? categorySection = null)
    {
        if (_vm is not { } vm) return;
        if (_settingsWindow is { } open)
        {
            open.ViewModel.ShowPage(page);
            open.Activate();
            return;
        }
        if (vm.IsFullScreen) vm.IsFullScreen = false;

        var section = categorySection ?? (vm.IsVodSection ? vm.Section : AppSection.Live);
        var window = new SettingsWindow(new SettingsViewModel(vm, page, section)) { Owner = _window };
        _settingsWindow = window;
        window.Closed += (_, _) => _settingsWindow = null; // Windows gives the keyboard back to the main window
        Log.Info($"Configurações abertas em {page}");
        if (App.IsAutoTest)
        {
            // The self-test drives the window itself and must not take the keyboard from whoever uses the PC.
            window.ShowActivated = false;
            window.Show();
        }
        else
        {
            window.ShowDialog();
        }
    }

    // ---- Category lists: right click ------------------------------------------------------------

    /// <summary>A right click must not open the category (the list would select it): only the menu opens.</summary>
    public void OnCategoryRightButtonDown(object sender, MouseButtonEventArgs e) => e.Handled = true;

    /// <summary>"Esconder esta categoria" on the provider's categories (not on Favoritos and the like).</summary>
    private void OnCategoryRightButtonUp(object sender, MouseButtonEventArgs e) => ShowCategoryMenu(sender, e);

    /// <summary>The same menu for the movie and series categories (called by VodPage).</summary>
    public void ShowCategoryMenu(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (_vm is not { } vm || sender is not ListBox list) return;
        if (e.OriginalSource is not DependencyObject source
            || ItemsControl.ContainerFromElement(list, source) is not ListBoxItem { DataContext: CategoryItem { IsSpecial: false } category })
        {
            return;
        }

        var menu = new ContextMenu { PlacementTarget = list, Placement = PlacementMode.MousePoint };
        var hide = new MenuItem { Header = "Esconder esta categoria", Icon = MenuGlyph("") };
        hide.Click += (_, _) => vm.HideCategoryCommand.Execute(category);
        menu.Items.Add(hide);
        var manage = new MenuItem { Header = "Escolher as categorias…" };
        manage.Click += (_, _) => OpenSettings(SettingsPage.Categorias, vm.IsVodSection ? vm.Section : AppSection.Live);
        menu.Items.Add(manage);
        LastMenu = menu;
        menu.IsOpen = true;
    }

    private static TextBlock MenuGlyph(string glyph) => new()
    {
        Text = glyph,
        FontFamily = (FontFamily)Application.Current.Resources["IconFont"],
        FontSize = 13,
    };

    // ---- Audio and subtitle menus --------------------------------------------------------------

    private async void OnAudioClick(object sender, RoutedEventArgs e)
    {
        if (_vm is not { } vm || sender is not FrameworkElement anchor) return;
        var choices = await vm.GetAudioChoicesAsync();
        ShowTrackMenu(anchor, choices, "Este canal não informou faixas de áudio.",
            choices.Count == 1 ? "Este canal só tem esta faixa de áudio." : null,
            c => _ = vm.SelectAudioAsync(c));
    }

    private async void OnSubtitlesClick(object sender, RoutedEventArgs e)
    {
        if (_vm is not { } vm || sender is not FrameworkElement anchor) return;
        var choices = await vm.GetSubtitleChoicesAsync();
        var real = choices.Count(c => c.Id >= 0);
        ShowTrackMenu(anchor, real == 0 ? [] : choices, "Este canal não tem legendas.", null,
            c => _ = vm.SelectSubtitleAsync(c));
    }

    private static void ShowTrackMenu(FrameworkElement anchor, IReadOnlyList<TrackChoice> choices, string emptyText,
        string? note, Action<TrackChoice> pick)
    {
        var menu = NewMenu(anchor, PlacementMode.Top);
        if (choices.Count == 0) menu.Items.Add(new MenuItem { Header = emptyText, IsEnabled = false });
        foreach (var choice in choices)
        {
            var item = new MenuItem { Header = choice.Label, IsCheckable = true, IsChecked = choice.IsCurrent };
            item.Click += (_, _) => pick(choice);
            menu.Items.Add(item);
        }
        if (note is not null)
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(new MenuItem { Header = note, IsEnabled = false });
        }
        menu.IsOpen = true;
    }

    /// <summary>
    /// A menu opened from an icon button would inherit the icon font (no letters, only boxes), so
    /// it gets the text font explicitly.
    /// </summary>
    private static ContextMenu NewMenu(FrameworkElement anchor, PlacementMode placement) => new()
    {
        PlacementTarget = anchor,
        Placement = placement,
        FontFamily = (FontFamily)Application.Current.Resources["TextFont"],
        FontSize = 13.5,
        FontWeight = FontWeights.Normal,
    };

    private static T? FindDescendant<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match) return match;
            if (FindDescendant<T>(child) is { } deeper) return deeper;
        }
        return null;
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(IntPtr hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern int SetWindowLong(IntPtr hwnd, int index, int value);
}
