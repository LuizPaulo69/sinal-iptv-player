using System.Reflection;
using System.Windows;
using System.Windows.Threading;
using IptvPlayer.App.Services;
using IptvPlayer.App.ViewModels;
using IptvPlayer.Core;
using IptvPlayer.Core.Settings;

namespace IptvPlayer.App;

public partial class App : Application
{
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var options = StartupOptions.Parse(e.Args);
        var paths = new AppPaths(options.DataDir ?? AppPaths.DefaultRoot);
        options.AccountFile = paths.AccountFile;
        Log.Init(paths.Logs);
        var version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3);
        Log.Info($"Sinal IPTV Player {version} abrindo{(options.AutoTestDir is null ? "" : " (autoteste)")}");

        DispatcherUnhandledException += OnUiException;
        AppDomain.CurrentDomain.UnhandledException += (_, ev) =>
            Log.Error("Erro fatal", ev.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, ev) =>
        {
            Log.Warn("Tarefa com erro não observado", ev.Exception);
            ev.SetObserved();
        };

        var settings = new SettingsService(new SettingsStore(paths.SettingsFile));
        // The self-test never asks the real GitHub: only the address it is given, if any.
        var updatesUrl = options.UpdatesUrl ?? (options.AutoTestDir is null ? ReleaseCheck.LatestReleaseApi : null);
        var updates = new UpdateService(settings, updatesUrl, Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0, 0));
        var env = new AppEnvironment(paths, settings, updates);

        PlayerService player;
        try
        {
            LibVLCSharp.Shared.Core.Initialize();
            player = new PlayerService(Dispatcher, settings.Current);
        }
        catch (Exception ex)
        {
            Log.Error("O VLC não abriu", ex);
            MessageBox.Show("O motor de vídeo (VLC) não abriu. Reinstale o app ou me mande o log em " + paths.Logs,
                "Sinal IPTV Player", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        LogoCache.Current = new LogoCache(paths.Logos);
        LogoCache.Posters = new LogoCache(paths.Posters, decodeHeight: 360, maxInMemory: 300, maxDiskMegabytes: 300);
        var main = new MainViewModel(Http.Create(), player, new AccountStore(paths.AccountFile), env);
        var window = new MainWindow(player) { DataContext = main };
        MainWindow = window;

        if (options.AutoTestDir is { } dir)
        {
            IsAutoTest = true;
            window.ShowActivated = false; // do not steal the keyboard from whoever is using the PC
            window.Show();
            var code = await new AutoTest(window, main, player, options, dir).RunAsync();
            window.Close();
            Shutdown(code);
            return;
        }

        window.Show();
        await main.StartAsync();
        _ = updates.CheckIfDueAsync();
    }

    /// <summary>Running the self-test: windows open without taking the keyboard from whoever uses the PC.</summary>
    public static bool IsAutoTest { get; private set; }

    private void OnUiException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error("Erro não tratado na tela", e.Exception);
        e.Handled = true;
        MessageBox.Show("Algo deu errado, mas o app continua aberto. Se repetir, me mande o log da pasta " +
                        (Log.Directory ?? "logs") + ".", "Sinal IPTV Player", MessageBoxButton.OK, MessageBoxImage.Warning);
    }
}
