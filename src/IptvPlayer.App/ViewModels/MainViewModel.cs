using CommunityToolkit.Mvvm.ComponentModel;
using IptvPlayer.App.Services;
using IptvPlayer.Core;
using IptvPlayer.Core.Library;
using IptvPlayer.Core.Xtream;

namespace IptvPlayer.App.ViewModels;

/// <summary>Decides which screen is up: checking the saved login, the login form, or the channels.</summary>
public sealed partial class MainViewModel(HttpClient http, PlayerService player, AccountStore store, AppEnvironment env) : ObservableObject
{
    [ObservableProperty]
    private object? _current;

    public PlayerService Player { get; } = player;

    /// <summary>Normal launch: use the saved login if there is one.</summary>
    public async Task StartAsync()
    {
        var saved = store.Load();
        if (saved is null)
        {
            ShowLogin(null, null);
            return;
        }

        // With a list saved on disk the channels show up at once; the login is checked behind them.
        var data = new AccountData(env.Paths.Root, saved);
        var cached = await data.Catalog.LoadAsync();
        if (cached is not null)
        {
            Log.Scrub = s => Secrets.Redact(s, saved);
            var client = new XtreamClient(http, saved);
            var browser = OpenBrowser(client, cached.Account, data, saved);
            await browser.ShowSavedAsync(cached);
            _ = CheckLoginBehindAsync(browser, client, saved);
            return;
        }

        Current = new StartingViewModel("Entrando…");
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await ConnectAsync(saved, remember: true, cts.Token);
        }
        catch (Exception e) when (e is XtreamException or OperationCanceledException)
        {
            Log.Warn("Login salvo não entrou", e);
            ShowLogin(saved, LoginErrorText(e));
        }
    }

    private async Task CheckLoginBehindAsync(BrowserViewModel browser, XtreamClient client, XtreamAccount account)
    {
        AccountInfo info;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            // Off the UI thread: the first request of the session also warms up the whole HTTP stack,
            // which took ~280 ms of a frozen window when done here.
            info = await Task.Run(() => client.LoginAsync(cts.Token));
        }
        catch (XtreamException e) when (e.Kind is XtreamErrorKind.InvalidCredentials or XtreamErrorKind.AccessDenied)
        {
            Log.Warn("O login salvo foi recusado", e);
            if (!ReferenceEquals(Current, browser)) return;
            await browser.CloseForLoginAsync();
            ShowLogin(account, e.Message);
            return;
        }
        catch (Exception e) when (e is XtreamException or OperationCanceledException)
        {
            Log.Warn("Servidor sem resposta ao abrir; seguindo com a lista salva", e);
            browser.ShowOffline(LoginErrorText(e));
            return;
        }

        Log.Info($"Login ok em {account.Server}: {info.Status}, telas {info.MaxConnections}, formatos [{string.Join(",", info.AllowedOutputFormats)}]");
        if (!ReferenceEquals(Current, browser)) return;
        browser.SetAccount(info);
        await browser.RefreshListAsync();
    }

    public void ShowLogin(XtreamAccount? previous, string? error)
    {
        Current = new LoginViewModel(ConnectAsync, previous, error);
    }

    /// <summary>Checks the login with the panel and, if it works, opens the channel screen.</summary>
    public async Task ConnectAsync(XtreamAccount account, bool remember, CancellationToken ct)
    {
        Log.Scrub = s => Secrets.Redact(s, account);
        var client = new XtreamClient(http, account);
        var info = await Task.Run(() => client.LoginAsync(ct), ct);
        Log.Info($"Login ok em {account.Server}: {info.Status}, telas {info.MaxConnections}, formatos [{string.Join(",", info.AllowedOutputFormats)}]");

        try
        {
            if (remember) store.Save(account);
            else store.Delete();
        }
        catch (Exception e)
        {
            Log.Warn("Não consegui salvar o login", e);
        }

        var data = new AccountData(env.Paths.Root, account);
        var cached = await data.Catalog.LoadAsync(ct);
        var browser = OpenBrowser(client, info, data, account);
        _ = browser.StartAsync(cached);
    }

    private BrowserViewModel OpenBrowser(XtreamClient client, AccountInfo? info, AccountData data, XtreamAccount account)
    {
        var profile = data.Profile.Load();
        var browser = new BrowserViewModel(client, info, Player, data, profile, env);
        browser.LogoutRequested += () =>
        {
            store.Delete();
            ShowLogin(account with { Password = "" }, null);
        };
        Current = browser;
        return browser;
    }

    private static string LoginErrorText(Exception e) =>
        e is XtreamException xe ? xe.Message : "O servidor demorou demais para responder. Tente de novo em instantes.";
}
