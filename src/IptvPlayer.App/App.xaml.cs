using System.Reflection;
using System.Windows;
using System.Windows.Threading;
using IptvPlayer.App.Services;
using IptvPlayer.App.ViewModels;
using IptvPlayer.Core;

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

        PlayerService player;
        try
        {
            LibVLCSharp.Shared.Core.Initialize();
            player = new PlayerService(Dispatcher);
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
        var main = new MainViewModel(Http.Create(), player, new AccountStore(paths.AccountFile), paths.Root);
        var window = new MainWindow(player) { DataContext = main };
        MainWindow = window;

        if (options.AutoTestDir is { } dir)
        {
            window.ShowActivated = false; // do not steal the keyboard from whoever is using the PC
            window.Show();
            var code = await new AutoTest(window, main, player, options, dir).RunAsync();
            window.Close();
            Shutdown(code);
            return;
        }

        window.Show();
        await main.StartAsync();
    }

    private void OnUiException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error("Erro não tratado na tela", e.Exception);
        e.Handled = true;
        MessageBox.Show("Algo deu errado, mas o app continua aberto. Se repetir, me mande o log da pasta " +
                        (Log.Directory ?? "logs") + ".", "Sinal IPTV Player", MessageBoxButton.OK, MessageBoxImage.Warning);
    }
}
