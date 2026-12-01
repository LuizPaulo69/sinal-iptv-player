using System.Net;
using System.Text.Json;
using IptvPlayer.Core;
using IptvPlayer.Core.Settings;

namespace IptvPlayer.App.Services;

/// <summary>What every screen may need besides the account: where files go, the settings and the update check.</summary>
public sealed record AppEnvironment(AppPaths Paths, SettingsService Settings, UpdateService Updates);

/// <summary>
/// The app-wide settings: read once at startup, saved at every change, and each change announced to the
/// screens that show it. Used on the UI thread only.
/// </summary>
public sealed class SettingsService(SettingsStore store)
{
    public AppSettings Current { get; } = store.Load();

    /// <summary>How the settings were when the app opened (some, like the sound output, only count from there).</summary>
    public AppSettings AtStartup { get; } = store.Load();

    public event Action? Changed;

    public void Update(Action<AppSettings> change)
    {
        change(Current);
        Current.Normalize();
        try
        {
            store.Save(Current);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Warn("Não consegui salvar as configurações", e);
        }
        Changed?.Invoke();
    }
}

public enum UpdateState
{
    /// <summary>Not asked in this session (or the check is turned off).</summary>
    Idle,
    Checking,
    UpToDate,
    Available,
    Failed,
}

/// <summary>
/// Whether a newer version is out: asked to GitHub at most once every 20 hours when the app opens (if the
/// user did not turn it off), or right away from Configurações. A newer version found once keeps being
/// announced, even offline, until the app is updated.
/// </summary>
public sealed class UpdateService
{
    private static readonly TimeSpan CheckEvery = TimeSpan.FromHours(20);

    private readonly SettingsService _settings;
    private readonly string? _apiUrl;
    private readonly Lazy<HttpClient> _http = new(() =>
        new HttpClient(new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            ConnectTimeout = TimeSpan.FromSeconds(8),
        })
        { Timeout = TimeSpan.FromSeconds(15) });

    /// <param name="apiUrl">GitHub's address for the latest release; another one in the self-test; null turns the check off.</param>
    public UpdateService(SettingsService settings, string? apiUrl, Version current)
    {
        _settings = settings;
        _apiUrl = apiUrl;
        Current = new Version(current.Major, current.Minor, Math.Max(0, current.Build));
        var known = UpdateVersion.Parse(settings.Current.NewestVersion);
        if (known is not null && UpdateVersion.IsNewer(known, Current))
        {
            Available = new ReleaseInfo(known, settings.Current.NewestVersionUrl ?? ReleaseCheck.ProjectUrl + "/releases/latest");
            State = UpdateState.Available;
        }
    }

    public Version Current { get; }
    public string CurrentText => UpdateVersion.Text(Current);
    public UpdateState State { get; private set; }

    /// <summary>A version newer than the one running, or null.</summary>
    public ReleaseInfo? Available { get; private set; }

    public bool IsEnabled => _apiUrl is not null;

    public event Action? Changed;

    /// <summary>One line for the Sobre page.</summary>
    public string StatusText => State switch
    {
        UpdateState.Checking => "Procurando versão nova…",
        UpdateState.Available when Available is { } a => $"A versão {UpdateVersion.Text(a.Version)} está disponível.",
        UpdateState.UpToDate => $"Você está na versão mais nova ({CurrentText}).",
        UpdateState.Failed => "Não consegui falar com o GitHub agora. Tente de novo mais tarde.",
        _ when !IsEnabled => "A procura de versão nova está desligada neste modo.",
        _ when _settings.Current.LastUpdateCheck is { } last => $"Última procura: {When(last)}.",
        _ => "Ainda não procurei versão nova.",
    };

    /// <summary>At startup: asks only if the user allows it and the last answer is old.</summary>
    public Task CheckIfDueAsync()
    {
        var s = _settings.Current;
        if (!IsEnabled || !s.CheckForUpdates) return Task.CompletedTask;
        if (s.LastUpdateCheck is { } last && DateTimeOffset.Now - last < CheckEvery && last <= DateTimeOffset.Now)
            return Task.CompletedTask;
        return CheckNowAsync();
    }

    public async Task CheckNowAsync()
    {
        if (_apiUrl is not { } url || State == UpdateState.Checking) return;
        State = UpdateState.Checking;
        Changed?.Invoke();
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var http = _http.Value;
            var version = CurrentText;
            var latest = await Task.Run(() => ReleaseCheck.GetLatestAsync(http, url, version, cts.Token));
            _settings.Update(s =>
            {
                s.LastUpdateCheck = DateTimeOffset.Now;
                s.NewestVersion = latest is null ? null : UpdateVersion.Text(latest.Version);
                s.NewestVersionUrl = latest?.PageUrl;
            });
            Available = latest is not null && UpdateVersion.IsNewer(latest.Version, Current) ? latest : null;
            State = Available is null ? UpdateState.UpToDate : UpdateState.Available;
            Log.Info(latest is null
                ? "Versão nova: o GitHub não tem nenhuma publicada"
                : $"Versão nova: a mais recente é {UpdateVersion.Text(latest.Version)} (esta é {CurrentText})");
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or JsonException or IOException)
        {
            Log.Warn("Não consegui procurar versão nova", e);
            State = Available is null ? UpdateState.Failed : UpdateState.Available;
        }
        Changed?.Invoke();
    }

    private static string When(DateTimeOffset at)
    {
        var local = at.ToLocalTime();
        return local.Date == DateTime.Today ? $"hoje às {local:HH:mm}" : local.ToString("dd/MM 'às' HH:mm");
    }
}
