using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using IptvPlayer.Core;
using IptvPlayer.Core.Xtream;

namespace IptvPlayer.App.ViewModels;

public sealed partial class LoginViewModel : ObservableObject
{
    private readonly Func<XtreamAccount, bool, CancellationToken, Task> _connect;

    public LoginViewModel(Func<XtreamAccount, bool, CancellationToken, Task> connect, XtreamAccount? previous, string? error)
    {
        _connect = connect;
        if (previous is not null)
        {
            _server = previous.Server;
            _username = previous.Username;
            Password = previous.Password;
        }
        _error = error;
    }

    [ObservableProperty]
    private string _server = "";

    [ObservableProperty]
    private string _username = "";

    /// <summary>Kept out of bindings on purpose: WPF's PasswordBox does not bind, the view pushes it here.</summary>
    public string Password { get; set; } = "";

    [ObservableProperty]
    private bool _remember = true;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(LoginCommand))]
    private bool _isBusy;

    [ObservableProperty]
    private string? _error;

    /// <summary>Asks the view to put a password in the PasswordBox (pasted M3U link or saved login).</summary>
    public event Action<string>? PasswordFilled;

    public void AnnouncePassword()
    {
        if (Password.Length > 0) PasswordFilled?.Invoke(Password);
    }

    partial void OnServerChanged(string value)
    {
        // Providers usually send an M3U link with the login inside it. Pasting it fills everything.
        if (!value.Contains("username=", StringComparison.OrdinalIgnoreCase)) return;
        if (!ServerAddress.TryParse(value, out var parsed, out _) || parsed.Username is null) return;

        Server = parsed.BaseUrl;
        Username = parsed.Username;
        if (parsed.Password is not null)
        {
            Password = parsed.Password;
            PasswordFilled?.Invoke(parsed.Password);
        }
    }

    private bool CanLogin() => !IsBusy;

    [RelayCommand(CanExecute = nameof(CanLogin))]
    private async Task LoginAsync()
    {
        Error = null;

        if (!ServerAddress.TryParse(Server, out var parsed, out var problem))
        {
            Error = problem;
            return;
        }
        var user = string.IsNullOrWhiteSpace(Username) ? parsed.Username : Username.Trim();
        var pass = Password.Length > 0 ? Password : parsed.Password;
        if (string.IsNullOrEmpty(user) || string.IsNullOrEmpty(pass))
        {
            Error = "Preencha o usuário e a senha.";
            return;
        }

        Server = parsed.BaseUrl;
        IsBusy = true;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await _connect(new XtreamAccount(parsed.BaseUrl, user, pass), Remember, cts.Token);
        }
        catch (XtreamException e)
        {
            Error = e.Message;
        }
        catch (OperationCanceledException)
        {
            Error = "O servidor demorou demais para responder. Tente de novo em instantes.";
        }
        catch (Exception e)
        {
            Log.Error("Falha inesperada no login", e);
            Error = "Algo deu errado ao entrar. Tente de novo.";
        }
        finally
        {
            IsBusy = false;
        }
    }
}

/// <summary>Shown while a saved login is being checked at startup.</summary>
public sealed class StartingViewModel(string message)
{
    public string Message { get; } = message;
}
