using System.Windows;
using System.Windows.Controls;
using IptvPlayer.App.ViewModels;

namespace IptvPlayer.App.Views;

public partial class LoginView : UserControl
{
    private LoginViewModel? _vm;

    public LoginView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Loaded += (_, _) =>
        {
            // Land on the first empty field.
            if (ServerBox.Text.Length == 0) ServerBox.Focus();
            else if (UserBox.Text.Length == 0) UserBox.Focus();
            else PasswordBox.Focus();
        };
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_vm is not null) _vm.PasswordFilled -= OnPasswordFilled;
        _vm = e.NewValue as LoginViewModel;
        if (_vm is null) return;
        _vm.PasswordFilled += OnPasswordFilled;
        _vm.AnnouncePassword();
    }

    private void OnPasswordFilled(string password)
    {
        if (PasswordBox.Password != password) PasswordBox.Password = password;
    }

    private void OnPasswordChanged(object sender, RoutedEventArgs e)
    {
        if (_vm is not null) _vm.Password = PasswordBox.Password;
    }
}
