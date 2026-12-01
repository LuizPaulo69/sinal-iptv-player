using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using IptvPlayer.App.ViewModels;

namespace IptvPlayer.App.Views;

/// <summary>Configurações: its own window over the main one, so the channel keeps playing behind it.</summary>
public partial class SettingsWindow : Window
{
    private readonly SettingsViewModel _vm;

    public SettingsWindow(SettingsViewModel vm)
    {
        InitializeComponent();
        _vm = vm;
        DataContext = vm;
        vm.CloseRequested += Close;
        Closed += (_, _) =>
        {
            vm.CloseRequested -= Close;
            vm.Dispose();
        };
        PreviewKeyDown += OnKeyDown;
        // The keyboard starts on the list of pages (the self-test leaves the keyboard alone).
        if (!App.IsAutoTest) Loaded += (_, _) => PageList.Focus();
    }

    public SettingsViewModel ViewModel => _vm;

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        // Esc in the filter clears it first; with nothing to clear, it closes the window.
        if (Keyboard.FocusedElement is TextBox { Text.Length: > 0 } box)
        {
            box.Clear();
        }
        else
        {
            Close();
        }
        e.Handled = true;
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
