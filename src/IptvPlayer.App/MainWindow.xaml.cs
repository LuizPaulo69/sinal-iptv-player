using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Shell;
using IptvPlayer.App.Services;
using IptvPlayer.App.ViewModels;

namespace IptvPlayer.App;

public partial class MainWindow : Window
{
    private readonly PlayerService _player;
    private readonly WindowChrome _chrome;
    private bool _closingDone;
    private bool _isFullScreen;
    private (WindowState State, WindowStyle Style, ResizeMode Resize) _beforeFullScreen;

    public MainWindow(PlayerService player)
    {
        _player = player;
        InitializeComponent();
        _chrome = WindowChrome.GetWindowChrome(this);
        FitToScreen();
        StateChanged += (_, _) => OnStateChanged();
        SourceInitialized += (_, _) => OnStateChanged();
    }

    /// <summary>Borderless and maximized over the taskbar, or back to how the window was.</summary>
    public void SetFullScreen(bool on)
    {
        if (on == _isFullScreen) return;
        _isFullScreen = on;
        if (on)
        {
            _beforeFullScreen = (WindowState, WindowStyle, ResizeMode);
            CaptionButtons.Visibility = Visibility.Collapsed;
            // Without the custom frame, a borderless maximized window covers the whole monitor.
            WindowChrome.SetWindowChrome(this, null);
            // A window that is already maximized keeps the taskbar visible unless it is restored first.
            if (WindowState == WindowState.Maximized) WindowState = WindowState.Normal;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            WindowState = WindowState.Maximized;
            Activate();
        }
        else
        {
            WindowState = WindowState.Normal;
            WindowStyle = _beforeFullScreen.Style;
            ResizeMode = _beforeFullScreen.Resize;
            WindowChrome.SetWindowChrome(this, _chrome);
            CaptionButtons.Visibility = Visibility.Visible;
            WindowState = _beforeFullScreen.State == WindowState.Minimized ? WindowState.Normal : _beforeFullScreen.State;
        }
        OnStateChanged();
    }

    /// <summary>Starts at most 90% of the screen, so small laptop screens get a window that fits.</summary>
    private void FitToScreen()
    {
        var area = SystemParameters.WorkArea;
        Width = Math.Min(Width, Math.Max(MinWidth, area.Width * 0.9));
        Height = Math.Min(Height, Math.Max(MinHeight, area.Height * 0.9));
    }

    private void OnStateChanged()
    {
        var maximized = WindowState == WindowState.Maximized;
        // A maximized window with a custom frame hangs over the screen edges by the width of the
        // invisible resize border; pad the content back in so nothing is cut off.
        Root.Margin = maximized && !_isFullScreen ? MaximizedInset() : new Thickness(0);
        MaximizeButton.Content = maximized ? "" : "";
        MaximizeButton.ToolTip = maximized ? "Restaurar" : "Maximizar";
    }

    private Thickness MaximizedInset()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return new Thickness(0);
        var dpi = GetDpiForWindow(hwnd);
        if (dpi == 0) dpi = 96;
        var padded = GetSystemMetricsForDpi(SmCxPaddedBorder, dpi);
        var x = (GetSystemMetricsForDpi(SmCxSizeFrame, dpi) + padded) * 96.0 / dpi;
        var y = (GetSystemMetricsForDpi(SmCySizeFrame, dpi) + padded) * 96.0 / dpi;
        return new Thickness(x, y, x, y);
    }

    private void OnMinimizeClick(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);

    private void OnMaximizeClick(object sender, RoutedEventArgs e)
    {
        if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this);
        else SystemCommands.MaximizeWindow(this);
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => SystemCommands.CloseWindow(this);

    protected override async void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_closingDone || e.Cancel) return;

        if (DataContext is MainViewModel { Current: BrowserViewModel browser }) browser.FlushProfile();

        // VLC must let go of the video surface before the window is destroyed. Waiting here keeps
        // the window's message loop alive, which VLC needs to tear its video window down cleanly.
        e.Cancel = true;
        IsEnabled = false;
        await _player.ShutdownAsync();
        _closingDone = true;
        Close();
    }

    private const int SmCxSizeFrame = 32;
    private const int SmCySizeFrame = 33;
    private const int SmCxPaddedBorder = 92;

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetricsForDpi(int index, uint dpi);
}
