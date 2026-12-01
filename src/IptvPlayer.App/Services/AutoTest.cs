using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using IptvPlayer.App.ViewModels;
using IptvPlayer.App.Views;
using IptvPlayer.Core;
using IptvPlayer.Core.Settings;
using IptvPlayer.Core.Vod;

namespace IptvPlayer.App.Services;

/// <summary>
/// Scripted run used during development (--autoteste PASTA): logs in, opens a category, plays the
/// chosen channels and exercises the features asked for by switches, saving pictures of this window
/// (and the layer over the video) plus a report. Volume stays almost at zero. Use it with --dados
/// pointing to a scratch folder so the real saved login and lists are not touched.
/// With --servidor it types the login (and ticks "Lembrar" if --lembrar is given); without it, it
/// goes through the normal startup, which uses the saved login and the saved list.
/// </summary>
internal sealed class AutoTest(MainWindow window, MainViewModel main, PlayerService player, StartupOptions options, string dir)
{
    private readonly List<string> _report = [];
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly List<(long Start, long End)> _captures = []; // the test's own screenshots block the window
    private DispatcherTimer? _heartbeat;
    private long _lastBeat;
    private long _worstStallMs;
    private string _step = "abrindo";
    private string _worstStep = "";

    public async Task<int> RunAsync()
    {
        Directory.CreateDirectory(dir);
        StartHeartbeat();
        try
        {
            var browser = await LoginAsync();
            if (browser is null) return 1;
            browser.Volume = 7; // nearly silent, and a value VLC would not land on by itself

            // Building the main screen (once per start) is not the window freezing while in use:
            // report it apart and measure stalls from here on.
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            await Task.Delay(150);
            Report($"tela principal montada · maior parada na abertura: {_worstStallMs} ms");
            _worstStallMs = 0;
            _worstStep = "";
            var s = browser.Env.Settings.Current;
            Report($"configurações ao abrir: memória {s.BufferMs} ms · decodificação {(s.HardwareDecoding ? "placa" : "processador")} · " +
                   $"som {s.AudioOutput} · último canal ao abrir {(s.PlayLastChannelOnStart ? "sim" : "não")}");
            if (browser.NowPlaying is { } auto)
            {
                await WaitUntil(() => browser.Look is PlayerLook.Live or PlayerLook.Problem, 20);
                Report($"ao abrir: o último canal assistido abriu sozinho: {auto.Name} · {browser.Look} · {browser.StatusText}");
                Capture("0-ultimo-canal.png");
            }

            if (!await WaitUntil(() => browser.Categories.Count > 2 || browser.CategoriesMessage is not null, 60))
            {
                Report("lista: não chegou em 60 s");
                return 1;
            }
            await WaitUntil(() => !browser.IsRefreshing, 60);
            Report($"lista: {browser.Categories.Count - 2} categorias · {browser.ListStatus} {browser.CategoriesMessage}");
            if (browser.Categories.Count <= 2) return 1;

            var real = browser.Categories.Where(c => !c.IsSpecial).ToList();
            var category = real[Math.Min(options.Category, real.Count - 1)];
            var sw = Stopwatch.StartNew();
            browser.SelectedCategory = category;
            await WaitUntil(() => browser.Channels.Count > 0 || browser.ChannelsMessage is not null, 10);
            Report($"canais de '{category.Name}': {browser.Channels.Count} em {sw.ElapsedMilliseconds} ms {browser.ChannelsMessage}");
            await Task.Delay(1200); // logos of the visible rows
            Capture("2-lista.png");

            if (options.Scroll) await ScrollTestAsync();
            if (options.Search is { } query) await SearchTestAsync(browser, query);
            if (options.Guide) await GuideTestAsync(browser);

            var listToPlay = browser.Channels;
            foreach (var (n, i) in options.Channels.Select((n, i) => (n, i)))
            {
                if (n >= listToPlay.Count) continue;
                await PlayAndReportAsync(browser, listToPlay[n], i);
            }

            if (browser.Look == PlayerLook.Live) await ControlsTestAsync();
            await MenuFontTestAsync();
            if (options.Tracks) await TracksTestAsync(browser);
            if (options.WatchSeconds > 0) await WatchAsync(browser, options.WatchSeconds);
            if (options.FullScreen) await FullScreenTestAsync(browser);
            if (options.Favorites.Count > 0) await FavoritesTestAsync(browser, category);
            if (options.Recents) await RecentsTestAsync(browser);
            if (options.Movies) await MoviesTestAsync(browser);
            if (options.Series) await SeriesTestAsync(browser);
            if (options.Movies || options.Series)
            {
                await browser.ShowSectionCommand.ExecuteAsync(AppSection.Live);
                await Task.Delay(500);
                Report($"de volta ao vivo: seção {browser.Section} · player {browser.Look} · {browser.StatusText}");
            }
            if (options.Settings) await SettingsTestAsync(browser);

            if (options.CloseWhilePlaying)
            {
                Report($"fechando com o canal tocando · maior travada da tela: {_worstStallMs} ms (durante: {_worstStep})");
                return 0;
            }

            await browser.StopCommand.ExecuteAsync(null);
            await Task.Delay(500);
            Capture("4-parado.png");

            if (options.SignOut)
            {
                await browser.LogoutCommand.ExecuteAsync(null);
                await Task.Delay(500);
                Capture("5-depois-de-sair.png");
                var form = main.Current as LoginViewModel;
                var formText = form is null
                    ? "NÃO apareceu"
                    : $"com servidor [{form.Server}], usuário [{form.Username}], senha {(form.Password.Length == 0 ? "vazia" : "PREENCHIDA")}";
                Report($"sair: tela de login {formText} · login salvo no disco: {File.Exists(options.AccountFile)}");
            }

            if (LogoCache.Current is { } logos) Report($"logos: {logos.Loaded} carregados, {logos.Failures} falharam");
            Report($"maior travada da tela, fora as capturas do teste: {_worstStallMs} ms (durante: {_worstStep})");
            return 0;
        }
        catch (Exception e)
        {
            Report("ERRO " + e);
            Log.Error("Autoteste quebrou", e);
            return 1;
        }
        finally
        {
            File.WriteAllLines(Path.Combine(dir, "resultado.txt"), _report);
        }
    }

    private async Task<BrowserViewModel?> LoginAsync()
    {
        var sw = Stopwatch.StartNew();
        if (options.Server is null)
        {
            var start = main.StartAsync();
            // With a saved list the channels show up before the login is even checked.
            await WaitUntil(() => main.Current is BrowserViewModel b && b.Categories.Count > 2 || start.IsCompleted, 40);
            if (main.Current is BrowserViewModel early && early.Categories.Count > 2)
                Report($"login salvo: canais na tela em {sw.ElapsedMilliseconds} ms (lista do disco)");
            await start;
            if (main.Current is not BrowserViewModel)
            {
                Report($"login salvo: NÃO entrou ({(main.Current as LoginViewModel)?.Error})");
                Capture("1-login-salvo-erro.png");
                return null;
            }
            Report($"login salvo: entrou em {sw.ElapsedMilliseconds} ms");
        }
        else
        {
            main.ShowLogin(null, null);
            var login = (LoginViewModel)main.Current!;
            await Task.Delay(800);

            // A pasted M3U link fills user and password by itself; only type what was given.
            login.Server = options.Server;
            if (options.Username is not null) login.Username = options.Username;
            if (options.Password is not null) login.Password = options.Password;
            login.AnnouncePassword();
            login.Remember = options.Remember;
            await Task.Delay(300);
            Capture("1-login.png");

            sw.Restart();
            await login.LoginCommand.ExecuteAsync(null);
            if (main.Current is not BrowserViewModel)
            {
                Report($"login: FALHOU em {sw.ElapsedMilliseconds} ms: {login.Error}");
                Capture("1-login-erro.png");
                return null;
            }
        }

        var browser = (BrowserViewModel)main.Current;
        Report($"login: ok em {sw.ElapsedMilliseconds} ms · {browser.AccountSummary} · login salvo no disco: {File.Exists(options.AccountFile)}");
        return browser;
    }

    private async Task PlayAndReportAsync(BrowserViewModel browser, ChannelItem item, int i)
    {
        var opensBefore = player.PlayCount;
        var sw = Stopwatch.StartNew();
        browser.SelectedChannel = item;
        if (options.DoubleClick)
        {
            // The second click of a double-click lands after the 300 ms zap delay already started it.
            await Task.Delay(380);
            browser.PlayChannelCommand.Execute(item);
        }
        await Task.Delay(50);
        if (!await WaitUntil(() => ReferenceEquals(browser.NowPlaying, item)
                                   && browser.Look is PlayerLook.Live or PlayerLook.Problem, 2))
        {
            Capture($"3-carregando-{i}.png"); // still connecting after 2 s: show what the user sees
            if (!await WaitUntil(() => browser.Look is PlayerLook.Live or PlayerLook.Problem, 5.5))
            {
                Report($"    aos 7 s ainda conectando, a tela diz: {browser.StatusText}");
                Capture($"3-demorando-{i}.png");
            }
        }
        await WaitUntil(() => ReferenceEquals(browser.NowPlaying, item)
                              && browser.Look is PlayerLook.Live or PlayerLook.Problem, 40);
        var elapsed = sw.ElapsedMilliseconds;
        var look = browser.Look;
        string? stats = null;

        if (look == PlayerLook.Live)
        {
            await Task.Delay(4000);
            await player.SnapshotAsync(Path.Combine(dir, $"3-video-{i}.png"));
            stats = await player.StatisticsAsync();
        }
        Capture($"3-canal-{i}.png");
        Report($"canal '{item.Name}': {look} em {elapsed} ms · {browser.StatusText} · {browser.MediaInfo} {browser.ProblemDetail}");
        Report($"    pedidos de abertura ao player para este canal: {player.PlayCount - opensBefore}");
        if (stats is not null) Report("    " + stats);

        if (options.Guide)
        {
            await WaitUntil(() => browser.ProgrammeMessage != "Buscando a programação…", 10);
            await WaitUntil(() => browser.ProgrammeTitle is null || browser.ProgrammeDescription is not null, 2);
            var programmes = browser.ScheduleRows.Count(r => !r.IsDay);
            var days = string.Join(", ", browser.ScheduleRows.Where(r => r.IsDay).Select(r => r.DayLabel));
            var now = browser.ScheduleRows.FirstOrDefault(r => r.IsNow);
            Report($"    programa: {browser.ProgrammeTitle ?? browser.ProgrammeMessage} · {browser.ProgrammeTime} · {browser.ProgrammeLeft} · " +
                   $"{browser.ProgrammeProgress:P0} · a seguir: {browser.NextProgrammeText}");
            Report($"    descrição: {Short(browser.ProgrammeDescription)} · grade: {programmes} programas ({days}) · " +
                   $"linha do agora: {(now is null ? "nenhuma" : $"{now.Time} {now.Title}")} · na lista: {item.NowTitle ?? "sem guia"}");
        }
    }

    /// <summary>The controls over the video outside full screen: they show, then hide after 3 s alone.</summary>
    private async Task ControlsTestAsync()
    {
        if (FindChild<BrowserView>(window) is not { } view) return;
        view.ShowFullScreenControls();
        await Task.Delay(300);
        Capture("3-controles.png");
        var shown = view.IsFullScreenBarVisible;
        await Task.Delay(3500);
        Report($"controles sobre o vídeo: {(shown ? "apareceram" : "NÃO apareceram")} · " +
               $"depois de 3,5 s parados: {(view.IsFullScreenBarVisible ? "AINDA VISÍVEIS" : "sumiram")}");
    }

    /// <summary>Menus and tooltips opened from icon buttons must use the text font, not the icon font.</summary>
    private async Task MenuFontTestAsync()
    {
        if (FindChild<BrowserView>(window) is not { } view) return;
        view.OpenAccountMenu();
        await Task.Delay(500);
        if (view.LastMenu is { } menu)
        {
            var item = menu.Items.OfType<MenuItem>().FirstOrDefault();
            Report($"menu da conta: fonte '{menu.FontFamily.Source}' · item '{item?.Header}' em '{item?.FontFamily.Source}'");
            Report($"    itens: {string.Join(" | ", menu.Items.OfType<MenuItem>().Select(i => i.Header))}");
            SaveElement(menu, "10-menu-conta.png");
            menu.IsOpen = false;
        }

        var anchor = view.RefreshButtonForTest;
        var tip = new ToolTip { Content = "Atualizar a lista e o guia", PlacementTarget = anchor };
        tip.IsOpen = true;
        await Task.Delay(400);
        Report($"dica do botão: fonte '{tip.FontFamily.Source}'");
        SaveElement(tip, "10-dica.png");
        tip.IsOpen = false;
    }

    private void SaveElement(FrameworkElement element, string name)
    {
        try
        {
            var dpi = VisualTreeHelper.GetDpi(element);
            var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(
                (int)Math.Ceiling(element.ActualWidth * dpi.DpiScaleX), (int)Math.Ceiling(element.ActualHeight * dpi.DpiScaleY),
                dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
            bmp.Render(element);
            var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
            png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
            using var file = File.Create(Path.Combine(dir, name));
            png.Save(file);
        }
        catch (Exception e)
        {
            Report($"captura {name} falhou: {e.Message}");
        }
    }

    /// <summary>Waits for the programme guide and reports what the rows of the open category show.</summary>
    private async Task GuideTestAsync(BrowserViewModel browser)
    {
        var sw = Stopwatch.StartNew();
        _step = "esperando o guia";
        await WaitUntil(() => browser.IsGuideBusy || browser.Guide is not null, 10);
        if (!await WaitUntil(() => !browser.IsGuideBusy && (browser.Guide is not null || browser.GuideStatus is not null), 180))
            Report($"guia: não ficou pronto em 180 s · {browser.GuideStatus}");

        var guide = browser.Guide;
        Report($"guia: {(guide is null ? "nenhum" : $"{guide.ChannelCount} canais, {guide.ProgrammeCount} programas, até {guide.CoversUntil?.ToLocalTime():dd/MM HH:mm}")} " +
               $"em {sw.ElapsedMilliseconds} ms · {browser.GuideStatus}");
        var withGuide = browser.Channels.Count(c => c.HasGuide);
        Report($"    {withGuide} de {browser.Channels.Count} canais da lista com programação agora");
        Report("    primeiras linhas: " + string.Join(" | ", browser.Channels.Take(6).Select(c =>
            $"{c.Name}: {c.NowTitle ?? (c.HasGuide ? "(intervalo)" : "sem guia")}{(c.NowLeft is null ? "" : $" ({c.NowLeft}, {c.NowProgress:P0})")}")));
        await Task.Delay(400);
        Capture("2-lista-com-guia.png");
    }

    private static string Short(string? text) =>
        text is null ? "nenhuma" : text.Length <= 60 ? text : text[..60] + "…";

    private async Task SearchTestAsync(BrowserViewModel browser, string query)
    {
        var sw = Stopwatch.StartNew();
        browser.SearchText = query;
        await WaitUntil(() => browser.ChannelsTitle == "Busca", 5);
        Report($"busca '{query}': {browser.ChannelsCount} em {sw.ElapsedMilliseconds} ms · primeiros: " +
               string.Join(" | ", browser.Channels.Take(3).Select(c => $"{c.Name} ({c.CategoryName})")));
        await Task.Delay(700);
        Capture("2-busca.png");
        browser.SearchText = "";
        await WaitUntil(() => browser.ChannelsTitle != "Busca", 5);
    }

    private async Task FavoritesTestAsync(BrowserViewModel browser, CategoryItem category)
    {
        browser.SelectedCategory = category;
        await Task.Delay(300);
        foreach (var n in options.Favorites.Where(n => n < browser.Channels.Count))
            browser.ToggleFavoriteCommand.Execute(browser.Channels[n]);
        await Task.Delay(300);
        browser.SelectedCategory = browser.Favorites;
        await Task.Delay(500);
        Report($"favoritos: {browser.Favorites.Count} · lista: {string.Join(" | ", browser.Channels.Select(c => c.Name))}");
        Capture("6-favoritos.png");
    }

    private async Task RecentsTestAsync(BrowserViewModel browser)
    {
        browser.SelectedCategory = browser.Recents;
        await Task.Delay(500);
        Report($"últimos assistidos: {browser.Recents.Count} · lista: {string.Join(" | ", browser.Channels.Select(c => c.Name))}");
        Capture("7-recentes.png");
    }

    private async Task TracksTestAsync(BrowserViewModel browser)
    {
        var audio = await browser.GetAudioChoicesAsync();
        Report($"faixas de áudio: {string.Join(" | ", audio.Select(a => (a.IsCurrent ? "*" : "") + a.Label))}");
        var other = audio.FirstOrDefault(a => !a.IsCurrent);
        if (other is not null)
        {
            await browser.SelectAudioAsync(other);
            await Task.Delay(1500);
            var after = await browser.GetAudioChoicesAsync();
            Report($"    depois de escolher '{other.Label}': atual = {after.FirstOrDefault(a => a.IsCurrent)?.Label}");
        }
        var subtitles = await browser.GetSubtitleChoicesAsync();
        Report($"legendas: {string.Join(" | ", subtitles.Select(s => (s.IsCurrent ? "*" : "") + s.Label))}");
    }

    /// <summary>Lets the channel play and records what the player does (drops, reconnections).</summary>
    private async Task WatchAsync(BrowserViewModel browser, int seconds)
    {
        var looks = new List<string>();
        var last = "";
        var started = _clock.ElapsedMilliseconds;
        var end = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < end)
        {
            var now = $"{browser.Look}:{browser.StatusText}";
            if (now != last)
            {
                looks.Add($"{(_clock.ElapsedMilliseconds - started) / 1000.0:0.0}s {now}");
                last = now;
            }
            await Task.Delay(200);
        }
        Report($"observando {seconds} s: {string.Join(" → ", looks)}");
        Report($"    reconexões tentadas: {browser.ReconnectAttemptsTotal} · estado final: {browser.Look} · {browser.StatusText}");
        Capture("8-depois-de-observar.png");
    }

    private async Task FullScreenTestAsync(BrowserViewModel browser)
    {
        var view = FindChild<BrowserView>(window);

        // A double-click on the picture, as Windows would deliver it to the layer over the video
        // (the real mouse pointer is not touched).
        var byDoubleClick = await DoubleClickOverlayAsync(view);
        Report($"clique duplo no vídeo (simulado): {(byDoubleClick is null ? "camada não encontrada" : browser.IsFullScreen ? "entrou na tela cheia" : "NÃO entrou na tela cheia")}");
        if (!browser.IsFullScreen) browser.IsFullScreen = true;
        await Task.Delay(1200);
        view?.ShowFullScreenControls();
        await Task.Delay(400);
        Report($"tela cheia: janela {window.WindowState}/{window.WindowStyle} {window.ActualWidth:0}×{window.ActualHeight:0} · " +
               $"camada {(view?.OverlayWindow is { } ow ? $"{ow.ActualWidth:0}×{ow.ActualHeight:0}" : "AUSENTE")} · barra {(view?.IsFullScreenBarVisible == true ? "visível" : "escondida")}");
        Capture("9-tela-cheia.png");

        browser.ZapBy(+1);
        await Task.Delay(150);
        Capture("9-tela-cheia-trocando.png");
        await WaitUntil(() => browser.Look is PlayerLook.Live or PlayerLook.Problem, 20);
        await Task.Delay(800);
        Report($"    zap na tela cheia: {browser.NowPlaying?.Name} · {browser.Look} · aviso '{browser.OsdText}'");
        await Task.Delay(3500);
        Report($"    depois de 3,5 s parado: barra {(view?.IsFullScreenBarVisible == true ? "visível" : "escondida")} · aviso '{browser.OsdText}'");
        Capture("9-tela-cheia-limpa.png");

        await DoubleClickOverlayAsync(view);
        var leftByDoubleClick = !browser.IsFullScreen;
        if (browser.IsFullScreen) browser.IsFullScreen = false;
        await Task.Delay(1200);
        Report($"saiu da tela cheia ({(leftByDoubleClick ? "pelo clique duplo" : "o clique duplo NÃO tirou")}): " +
               $"janela {window.WindowState}/{window.WindowStyle} {window.ActualWidth:0}×{window.ActualHeight:0}");
        Capture("9-de-volta.png");
    }

    // ---- Configurações ---------------------------------------------------------------------------

    /// <summary>
    /// Configurações: a picture of every page, and each choice reaching where it matters: buffer and
    /// decoding in VLC's options, the audio language and the subtitles really picked, the guide correction
    /// on what is on now, a hidden category (side list, link and search), the history, the next episode
    /// turned off, and the new-version notice (from the fake GitHub of the test panel).
    /// </summary>
    private async Task SettingsTestAsync(BrowserViewModel browser)
    {
        if (FindChild<BrowserView>(window) is not { } view) return;
        _step = "configurações";
        var settings = browser.Env.Settings;
        if (browser.IsVodSection) await browser.ShowSectionCommand.ExecuteAsync(AppSection.Live);
        browser.SearchText = "";
        if (browser.Categories.FirstOrDefault(c => !c.IsSpecial) is { } first) browser.SelectedCategory = first;
        await Task.Delay(400);

        var sw = Stopwatch.StartNew();
        view.OpenSettings(SettingsPage.Reproducao);
        await WaitUntil(() => view.SettingsWindowForTest is { IsLoaded: true }, 5);
        if (view.SettingsWindowForTest is not { } win)
        {
            Report("configurações: a janela NÃO abriu");
            return;
        }
        var vm = win.ViewModel;
        Report($"configurações: abriu em {sw.ElapsedMilliseconds} ms · {win.ActualWidth:0}×{win.ActualHeight:0} · " +
               $"páginas: {string.Join(", ", vm.Pages.Select(p => p.Name))}");
        foreach (var page in vm.Pages)
        {
            vm.ShowPage(page.Page);
            await Task.Delay(page.Page is SettingsPage.Dados or SettingsPage.Categorias ? 1000 : 450);
            CaptureWindow(win, $"13-config-{page.Page.ToString().ToLowerInvariant()}.png");
        }
        Report($"    conta: {vm.Server} · {vm.Username} · {vm.AccountStatus} · {vm.Expires} · telas {vm.Screens} · formatos {vm.Formats} · {vm.ListInfo}");
        Report($"    dados: capas {vm.PostersSize} · logos {vm.LogosSize} · {vm.RecentsText} · {vm.ProgressText}");
        Report($"    atalhos: {vm.Shortcuts.Count} · sobre: {vm.VersionText} · {vm.UpdateStatus}");

        // Buffer and decoding: VLC gets them with the next channel, which still plays (on the processor).
        vm.ShowPage(SettingsPage.Reproducao);
        Pick(vm.Buffer, 5000);
        Pick(vm.Decoding, false);
        Report($"    escolhido: memória {settings.Current.BufferMs} ms · decodificação {(settings.Current.HardwareDecoding ? "placa" : "processador")} · " +
               $"salvo no disco: {File.Exists(browser.Env.Paths.SettingsFile) && File.ReadAllText(browser.Env.Paths.SettingsFile).Contains("\"bufferMs\": 5000")}");
        await PlayLiveAsync(browser, 101, "canal com memória de 5 s e processador");
        await Task.Delay(3000); // pictures decoded on the processor really reach the screen
        Report($"    opções do VLC: {string.Join(' ', player.LastMediaOptions)}");
        Report($"    {await player.StatisticsAsync()}");
        Pick(vm.Buffer, 2000);
        Pick(vm.Decoding, true);

        // Audio language: English on the channel with Portuguese and English; then Portuguese.
        foreach (var language in new[] { "en", "pt" })
        {
            Pick(vm.AudioLanguage, language);
            await PlayLiveAsync(browser, 108, $"áudio '{language}'");
            await Task.Delay(1500);
            var audio = await browser.GetAudioChoicesAsync();
            Report($"    faixas: {string.Join(" | ", audio.Select(a => (a.IsCurrent ? "*" : "") + a.Label))} · opções {string.Join(' ', player.LastMediaOptions)}");
        }
        Pick(vm.AudioLanguage, "");

        // The guide correction: what is on now moves with it.
        await PlayLiveAsync(browser, 101, "canal para o guia");
        await WaitUntil(() => browser.ProgrammeMessage != "Buscando a programação…", 10);
        vm.ShowPage(SettingsPage.Guia);
        var before = $"{browser.ProgrammeTime} {browser.ProgrammeTitle}";
        vm.ShiftLaterCommand.Execute(null);
        vm.ShiftLaterCommand.Execute(null);
        await Task.Delay(500);
        Report($"    guia: antes '{before}' · com {vm.GuideShiftText}: '{browser.ProgrammeTime} {browser.ProgrammeTitle}' · " +
               $"guia carregado {(browser.Guide is { } g ? $"com ajuste de {g.Shift.TotalMinutes:0} min" : "nenhum")}");
        Report($"    linha de conferência: {vm.GuidePreview}");
        CaptureWindow(win, "13-config-guia-ajustado.png");
        vm.ResetShiftCommand.Execute(null);
        await Task.Delay(300);
        Report($"    zerado: {vm.GuideShiftText} · '{browser.ProgrammeTime} {browser.ProgrammeTitle}'");

        // A hidden category leaves the side list and the search; the link under the list brings it back.
        vm.ShowPage(SettingsPage.Categorias);
        Pick(vm.CategorySection, AppSection.Live);
        await WaitUntil(() => vm.CategoryRows.Count > 0, 5);
        var many = vm.CategoryRows.FirstOrDefault(r => r.Name.Contains("5000"));
        var categoriesBefore = browser.Categories.Count;
        if (many is not null)
        {
            many.IsShown = false;
            await Task.Delay(400);
            browser.SearchText = "volume";
            await WaitUntil(() => browser.ChannelsTitle == "Busca", 5);
            await Task.Delay(300);
            Report($"    escondeu '{many.Name}': categorias {categoriesBefore} → {browser.Categories.Count} · link '{browser.HiddenLiveText}' ({browser.HiddenLiveCount}) · " +
                   $"busca 'volume': {browser.ChannelsCount} · {vm.CategorySummary}");
            browser.SearchText = "";
            await WaitUntil(() => browser.ChannelsTitle != "Busca", 5);
            Capture("13-categoria-escondida.png");
            CaptureWindow(win, "13-config-categoria-escondida.png");
            many.IsShown = true;
            await Task.Delay(300);
            Report($"    mostrou de novo: categorias {browser.Categories.Count} · escondidas {browser.HiddenLiveCount}");
        }
        vm.CategoryFilter = "teste";
        await Task.Delay(200);
        vm.HideAllCategoriesCommand.Execute(null);
        Report($"    filtro 'teste' e esconder todas: {vm.CategorySummary} · na lista ao lado: {string.Join(", ", browser.Categories.Where(c => !c.IsSpecial).Select(c => c.Name))}");
        vm.ShowAllCategoriesCommand.Execute(null);
        vm.CategoryFilter = "";
        Report($"    mostrar todas: {vm.CategorySummary}");
        Pick(vm.CategorySection, AppSection.Movies);
        await WaitUntil(() => vm.CategoriesEmptyText is not null || vm.CategoryRows.Any(r => r.CountText.Contains("filme")), 8);
        Report($"    filmes: {vm.CategoryRows.Count} categorias · {vm.CategoriesEmptyText ?? vm.CategorySummary} · botão baixar: {vm.CanDownloadCategories}");
        if (vm.CanDownloadCategories)
        {
            var download = Stopwatch.StartNew();
            await vm.DownloadCategoriesCommand.ExecuteAsync(null);
            await WaitUntil(() => vm.CategoryRows.Count > 0, 10);
            Report($"    'Baixar a lista agora': {vm.CategoryRows.Count} categorias de filmes em {download.ElapsedMilliseconds} ms · {vm.CategorySummary}");
            await Task.Delay(300);
            CaptureWindow(win, "13-config-categorias-filmes.png");
        }

        // Subtitles on the movie (it has Portuguese subtitles), then off; the movie categories by right click.
        var moviePage = await OpenVodSectionAsync(browser, AppSection.Movies, "13-filmes");
        if (moviePage is not null && browser.VodCategories.FirstOrDefault(c => c.Name == "Comédia") is { } comedy)
        {
            browser.HideCategoryCommand.Execute(comedy);
            await Task.Delay(400);
            Report($"    escondeu 'Comédia' pelo menu: {browser.VodCategories.Count(c => !c.IsSpecial)} categorias · link '{browser.HiddenVodText}'");
            Capture("13-filmes-categoria-escondida.png");
            browser.SetCategoriesHidden(AppSection.Movies, [comedy.Id], hidden: false);
        }
        if (moviePage is not null && browser.VodCategories.FirstOrDefault(c => c.Name == "Ação") is { } action)
        {
            browser.SelectedVodCategory = action;
            await Task.Delay(300);
            if (browser.VodItems.FirstOrDefault(p => p.Id == 20001) is { } movie)
            {
                foreach (var subtitles in new[] { "pt", AppSettings.SubtitlesOff })
                {
                    Pick(vm.Subtitles, subtitles);
                    await OpenDetailsAsync(browser, movie, null);
                    browser.PlayDetailsCommand.Execute(null);
                    if (await WaitPlayingAsync(browser, $"filme com legendas '{subtitles}'"))
                    {
                        await Task.Delay(2500);
                        var subs = await browser.GetSubtitleChoicesAsync();
                        Report($"    legendas: {string.Join(" | ", subs.Select(t => (t.IsCurrent ? "*" : "") + t.Label))} · opções {string.Join(' ', player.LastMediaOptions)}");
                        if (subtitles == "pt") Capture("13-filme-legenda.png");
                    }
                    await browser.BackFromVodCommand.ExecuteAsync(null);
                    await Task.Delay(500);
                }
            }
        }
        Pick(vm.Subtitles, "");

        // Next episode turned off: the end of the episode goes back to the series page.
        vm.AutoNextEpisode = false;
        if (await OpenVodSectionAsync(browser, AppSection.Series, "13-series") is not null)
        {
            browser.SearchText = "a volta";
            await WaitUntil(() => browser.VodTitle == "Busca", 5);
            if (browser.VodItems.FirstOrDefault(p => p.Id == 30001) is { } series)
            {
                await OpenDetailsAsync(browser, series, null);
                browser.PlayDetailsCommand.Execute(null);
                if (await WaitPlayingAsync(browser, "episódio sem o próximo sozinho"))
                {
                    await Task.Delay(1500);
                    var title = browser.VodNowTitle;
                    await browser.SeekToAsync(Math.Max(0, browser.VodLengthMs - 4000));
                    var back = await WaitUntil(() => !browser.IsVodPlaying, 25);
                    Report($"    no fim do episódio '{title}': {(back ? $"voltou para a página da série ('{browser.Details?.Title}', botão '{browser.Details?.PlayLabel}')" : $"NÃO voltou ({browser.UpNextText ?? browser.StatusText})")}");
                    Capture("13-serie-sem-proximo.png");
                }
            }
            browser.SearchText = "";
        }
        vm.AutoNextEpisode = true;
        await browser.ShowSectionCommand.ExecuteAsync(AppSection.Live);
        await Task.Delay(400);

        // History: two clicks to clear the recents.
        vm.ShowPage(SettingsPage.Dados);
        await Task.Delay(600);
        var recents = browser.RecentsCount;
        await vm.ClearRecents.ClickCommand.ExecuteAsync(null);
        var armed = $"{vm.ClearRecents.IsArmed} '{vm.ClearRecents.Text}'";
        await Task.Delay(300);
        CaptureWindow(win, "13-config-dados-confirmar.png");
        await vm.ClearRecents.ClickCommand.ExecuteAsync(null);
        Report($"    últimos assistidos: {recents} → {browser.RecentsCount} · primeiro clique: {armed} · contagem na lista {browser.Recents.Count}");

        // A new version, from the fake GitHub: Sobre, the dot on the account button and its menu.
        if (browser.Env.Updates.IsEnabled)
        {
            vm.ShowPage(SettingsPage.Sobre);
            await vm.UpdateButtonCommand.ExecuteAsync(null);
            await WaitUntil(() => browser.Env.Updates.State is not UpdateState.Checking, 25);
            Report($"    versão nova: {vm.UpdateStatus} · botão '{vm.UpdateButtonText}' · ponto azul na conta: {browser.HasUpdate}");
            await Task.Delay(300);
            CaptureWindow(win, "13-config-sobre-versao-nova.png");
        }
        else
        {
            Report("    versão nova: procura desligada (sem --atualizacoes)");
        }

        // Left on for the next opening of the self-test: the last channel plays by itself.
        vm.PlayLastChannelOnStart = true;
        if (browser.Categories.FirstOrDefault(c => !c.IsSpecial) is { } formats) browser.SelectedCategory = formats;
        await Task.Delay(300);
        await PlayLiveAsync(browser, 101, "último canal antes de fechar");
        Report($"    deixado para a próxima abertura: último canal ao abrir = {settings.Current.PlayLastChannelOnStart}");

        win.Close();
        await Task.Delay(400);
        Report($"configurações: fechou ({(view.SettingsWindowForTest is null ? "ok" : "AINDA ABERTA")}) · maior travada da tela até aqui: {_worstStallMs} ms (durante: {_worstStep})");

        if (browser.HasUpdate)
        {
            view.OpenAccountMenu();
            await Task.Delay(500);
            if (view.LastMenu is { } menu)
            {
                Report($"    menu da conta: {string.Join(" | ", menu.Items.OfType<MenuItem>().Select(i => i.Header))}");
                SaveElement(menu, "13-menu-versao-nova.png");
                menu.IsOpen = false;
            }
        }
    }

    private static void Pick(ChoiceGroup group, object value)
    {
        if (group.Items.FirstOrDefault(i => Equals(i.Value, value)) is { } item) item.IsSelected = true;
    }

    /// <summary>Plays a channel of the open category by its id and waits until it is on air (or fails).</summary>
    private async Task PlayLiveAsync(BrowserViewModel browser, long streamId, string what)
    {
        if (browser.Channels.FirstOrDefault(c => c.Channel.StreamId == streamId) is not { } item)
        {
            Report($"    {what}: canal {streamId} NÃO está na lista");
            return;
        }
        var sw = Stopwatch.StartNew();
        browser.SelectedChannel = item;
        browser.PlayChannelCommand.Execute(item);
        await Task.Delay(100);
        await WaitUntil(() => ReferenceEquals(browser.NowPlaying, item) && browser.Look is PlayerLook.Live or PlayerLook.Problem, 25);
        Report($"    {what}: {item.Name} · {browser.Look} em {sw.ElapsedMilliseconds} ms · {browser.MediaInfo}");
    }

    private void CaptureWindow(Window other, string name)
    {
        var start = _clock.ElapsedMilliseconds;
        try { WindowCapture.SavePng(other, Path.Combine(dir, name)); }
        catch (Exception e) { Report($"captura {name} falhou: {e.Message}"); }
        _captures.Add((start, _clock.ElapsedMilliseconds));
    }

    // ---- Movies and series ---------------------------------------------------------------------

    /// <summary>
    /// Movies: the grid and its posters, a movie page, playing (two audio tracks and a subtitle in the
    /// test file), seeking, pausing, coming back to "Continuar de …", resuming there, a movie that is
    /// off the air and one the panel sends without details.
    /// </summary>
    private async Task MoviesTestAsync(BrowserViewModel browser)
    {
        var page = await OpenVodSectionAsync(browser, AppSection.Movies, "11-filmes");
        if (page is null) return;

        await ScrollPostersAsync(page, "11-filmes-rolado.png");

        // A category with many movies, then the page of the first one.
        if (browser.VodCategories.FirstOrDefault(c => c.Name == "Ação") is { } action)
        {
            browser.SelectedVodCategory = action;
            await Task.Delay(300);
            Report($"    categoria '{browser.VodTitle}': {browser.VodCount}");
        }
        if (browser.VodItems.FirstOrDefault(p => p.Id == 20001) is not { } movie)
        {
            Report("    filme 20001 NÃO está na grade");
            return;
        }
        var details = await OpenDetailsAsync(browser, movie, "11-filme-pagina.png");
        Report($"    página: '{details?.Title}' · {details?.Meta} · original '{details?.OriginalTitle}' · botão '{details?.PlayLabel}' · " +
               $"trailer {(details?.TrailerUrl is null ? "não" : "sim")} · sinopse {(details?.Plot is null ? "NÃO" : "sim")} · {details?.Error}");

        // Play it, jump to 1:10, pause, come back.
        browser.PlayDetailsCommand.Execute(null);
        if (!await WaitPlayingAsync(browser, "filme")) return;
        await Task.Delay(2500);
        var audio = await browser.GetAudioChoicesAsync();
        var subtitles = await browser.GetSubtitleChoicesAsync();
        Report($"    áudio: {string.Join(" | ", audio.Select(a => (a.IsCurrent ? "*" : "") + a.Label))} · " +
               $"legendas: {string.Join(" | ", subtitles.Select(s => (s.IsCurrent ? "*" : "") + s.Label))}");
        await browser.SeekToAsync(70_000);
        await Task.Delay(2500);
        Report($"    pulou para 1:10: posição {browser.VodPositionText} de {browser.VodLengthText} · {browser.Look}");
        await browser.TogglePauseCommand.ExecuteAsync(null);
        await Task.Delay(1500);
        var pausedAt = browser.VodPositionMs;
        await Task.Delay(1500);
        var view = FindChild<BrowserView>(window);
        Capture("11-filme-pausado.png");
        Report($"    pausado: {browser.IsPaused} · posição parada: {(browser.VodPositionMs - pausedAt < 300 ? "sim" : $"NÃO (andou {browser.VodPositionMs - pausedAt} ms)")} · " +
               $"barra {(view?.IsFullScreenBarVisible == true ? "visível" : "ESCONDIDA")}");
        await browser.TogglePauseCommand.ExecuteAsync(null);
        await Task.Delay(1000);
        await browser.BackFromVodCommand.ExecuteAsync(null);
        await Task.Delay(800);
        Report($"    voltou: página '{browser.Details?.Title}' · botão '{browser.Details?.PlayLabel}' · do começo {browser.Details?.CanPlayFromStart} · " +
               $"barra {browser.Details?.Progress:P0} · capa na grade {movie.Progress:P0}");
        Capture("11-filme-continuar.png");

        // "Continuar de …" starts where it stopped.
        browser.PlayDetailsCommand.Execute(null);
        if (await WaitPlayingAsync(browser, "filme de novo"))
        {
            await Task.Delay(1500);
            Report($"    retomou em {browser.VodPositionText} (parou em {VodText.Clock(pausedAt)})");
        }
        await browser.BackFromVodCommand.ExecuteAsync(null);
        await Task.Delay(500);

        // Off the air (404) and without details.
        browser.SearchText = "segredo em planalto";
        await WaitUntil(() => browser.VodTitle == "Busca", 5);
        Report($"    busca 'segredo em planalto': {browser.VodCount} · primeiros: {string.Join(" | ", browser.VodItems.Take(3).Select(p => p.Title))}");
        Capture("11-filmes-busca.png");
        if (browser.VodItems.FirstOrDefault(p => p.Id == 20013) is { } gone)
        {
            await OpenDetailsAsync(browser, gone, null);
            var sw = Stopwatch.StartNew();
            browser.PlayDetailsCommand.Execute(null);
            await WaitUntil(() => browser.Look == PlayerLook.Problem, 30);
            Report($"    filme fora do ar: {browser.Look} em {sw.ElapsedMilliseconds} ms · '{browser.ProblemTitle}' · {browser.ProblemDetail}");
            Capture("11-filme-fora-do-ar.png");
            await browser.BackFromVodCommand.ExecuteAsync(null);
        }
        browser.SearchText = "";
        await WaitUntil(() => browser.VodTitle != "Busca", 5);

        if (browser.VodCategories.FirstOrDefault(c => c.Name == "Ação") is { } again) browser.SelectedVodCategory = again;
        await Task.Delay(300);
        if (browser.VodItems.FirstOrDefault(p => p.Id == 20007) is { } bare)
        {
            var d = await OpenDetailsAsync(browser, bare, "11-filme-sem-detalhes.png");
            Report($"    filme sem detalhes: '{d?.Title}' · {d?.Meta} · sinopse {(d?.Plot is null ? "nenhuma" : "sim")} · botão '{d?.PlayLabel}' · erro: {d?.Error ?? "nenhum"}");
        }

        browser.ToggleVodFavoriteCommand.Execute(null);
        browser.CloseDetailsCommand.Execute(null);
        if (browser.VodCategories.FirstOrDefault(c => c.Id == CategoryItem.ContinueId) is { } cont)
        {
            browser.SelectedVodCategory = cont;
            await Task.Delay(1200);
            Report($"    continuar assistindo: {string.Join(" | ", browser.VodItems.Select(p => $"{p.Title} ({p.Subtitle}, {p.Progress:P0})"))}");
            Capture("11-continuar.png");
        }
        if (browser.VodCategories.FirstOrDefault(c => c.Id == CategoryItem.FavoritesId) is { } favorites)
        {
            browser.SelectedVodCategory = favorites;
            await Task.Delay(300);
            Report($"    favoritos: {string.Join(" | ", browser.VodItems.Select(p => p.Title))}");
        }
    }

    /// <summary>
    /// Series: the grid, a series page with seasons, playing an episode to the end, the countdown to
    /// the next one, and the odd shapes panels send (seasons as arrays, no episodes).
    /// </summary>
    private async Task SeriesTestAsync(BrowserViewModel browser)
    {
        var page = await OpenVodSectionAsync(browser, AppSection.Series, "12-series");
        if (page is null) return;

        browser.SearchText = "a volta";
        await WaitUntil(() => browser.VodTitle == "Busca", 5);
        if (browser.VodItems.FirstOrDefault(p => p.Id == 30001) is not { } series)
        {
            Report("    série 30001 NÃO apareceu na busca");
            return;
        }
        var details = await OpenDetailsAsync(browser, series, "12-serie-pagina.png");
        Report($"    página: '{details?.Title}' · {details?.Meta} · {details?.Seasons.Count} temporadas · " +
               $"{details?.Episodes.Count} episódios na {details?.SelectedSeason?.Name} · primeiro: '{details?.Episodes.FirstOrDefault()?.Title}' · botão '{details?.PlayLabel}'");
        if (details?.Seasons.Count > 1)
        {
            browser.SelectSeasonItemCommand.Execute(details.Seasons[1]);
            await Task.Delay(300);
            Report($"    trocou para {details.SelectedSeason?.Name}: {details.Episodes.Count} episódios · " +
                   $"{string.Join(" | ", details.Episodes.Take(3).Select(e => $"{e.Number}. {e.Title} ({e.Duration})"))}");
            browser.SelectSeasonItemCommand.Execute(details.Seasons[0]);
            await Task.Delay(300);
        }

        // The first episode to its end: the countdown, then the next one by itself.
        browser.PlayDetailsCommand.Execute(null);
        if (!await WaitPlayingAsync(browser, "episódio")) return;
        await Task.Delay(2000);
        Report($"    tocando: '{browser.VodNowTitle}' · {browser.VodNowSubtitle} · {browser.VodLengthText} · próximo: {browser.NextEpisodeText}");
        Capture("12-episodio.png");
        var firstTitle = browser.VodNowTitle;
        await browser.SeekToAsync(Math.Max(0, browser.VodLengthMs - 5000));
        if (await WaitUntil(() => browser.UpNextText is not null, 20))
        {
            await Task.Delay(600);
            Capture("12-proximo-episodio.png");
            Report($"    no fim: '{browser.UpNextText}' · barra {(FindChild<BrowserView>(window)?.IsFullScreenBarVisible == true ? "visível" : "ESCONDIDA")}");
        }
        else
        {
            Report($"    no fim: a contagem NÃO apareceu · {browser.Look} · {browser.StatusText} · {browser.VodPositionText}/{browser.VodLengthText}");
        }
        var next = await WaitUntil(() => browser.VodNowTitle != firstTitle && browser.Look == PlayerLook.Live, 20);
        Report($"    próximo episódio sozinho: {(next ? $"'{browser.VodNowTitle}' · {browser.VodNowSubtitle}" : $"NÃO ({browser.VodNowTitle}, {browser.Look})")}");
        await Task.Delay(1500);
        await browser.BackFromVodCommand.ExecuteAsync(null);
        await Task.Delay(800);
        var d = browser.Details;
        Report($"    voltou: botão '{d?.PlayLabel}' · episódios: {string.Join(" | ", d?.Episodes.Take(3).Select(e => $"{e.Number} {(e.IsWatched ? "visto" : e.IsNext ? "PRÓXIMO" : "-")}") ?? [])}");
        Capture("12-serie-depois.png");

        browser.SearchText = "";
        await WaitUntil(() => browser.VodTitle != "Busca", 5);
        browser.SelectedVodCategory = browser.VodCategories.FirstOrDefault(c => c.Name == "Séries nacionais");
        await Task.Delay(300);
        foreach (var (id, what) in new[] { (30002L, "temporadas como listas"), (30004L, "lista única"), (30003L, "sem episódios") })
        {
            var item = browser.VodItems.FirstOrDefault(p => p.Id == id);
            if (item is null)
            {
                Report($"    série {id} ({what}) NÃO encontrada");
                continue;
            }
            var other = await OpenDetailsAsync(browser, item, id == 30003 ? "12-serie-vazia.png" : null);
            Report($"    série {id} ({what}): {other?.Seasons.Count} temporadas · " +
                   $"{other?.Seasons.Sum(s => s.Season.Episodes.Count)} episódios · botão '{other?.PlayLabel}' · aviso: {other?.Error ?? "nenhum"}");
        }
        browser.CloseDetailsCommand.Execute(null);

        if (browser.VodCategories.FirstOrDefault(c => c.Id == CategoryItem.ContinueId) is { } cont)
        {
            browser.SelectedVodCategory = cont;
            await Task.Delay(1200);
            Report($"    continuar assistindo: {string.Join(" | ", browser.VodItems.Select(p => $"{p.Title} {p.Badge} ({p.Subtitle})"))}");
            Capture("12-continuar.png");
        }
    }

    private async Task<VodPage?> OpenVodSectionAsync(BrowserViewModel browser, AppSection section, string picture)
    {
        _step = $"abrindo {section}";
        var sw = Stopwatch.StartNew();
        await browser.ShowSectionCommand.ExecuteAsync(section);
        await WaitUntil(() => browser.VodItems.Count > 0 || (!browser.IsVodLoading && browser.VodMessage is not null), 90);
        var shown = sw.ElapsedMilliseconds;
        await WaitUntil(() => !browser.IsVodBusy, 90);
        Report($"{(section == AppSection.Movies ? "filmes" : "séries")}: {browser.VodCategories.Count(c => !c.IsSpecial)} categorias · " +
               $"'{browser.VodTitle}' {browser.VodCount} · na tela em {shown} ms · {browser.VodStatus} {browser.VodMessage} · " +
               $"player {browser.Look}");
        if (FindChild<BrowserView>(window) is not { } view || FindChild<VodPage>(view) is not { } page)
        {
            Report("    tela de filmes e séries NÃO encontrada");
            return null;
        }
        await Task.Delay(2000); // the posters on screen
        Capture(picture + ".png");
        Report($"    {page.Columns} capas por linha · capas: {LogoCache.Posters?.Loaded} carregadas, {LogoCache.Posters?.Failures} falharam");
        return page;
    }

    private async Task ScrollPostersAsync(VodPage page, string picture)
    {
        if (FindChild<ListBox>(page, "PosterList") is not { } list || FindChild<ScrollViewer>(list) is not { } scroller) return;
        _step = "rolando as capas";
        for (var i = 0; i < 20; i++)
        {
            scroller.ScrollToVerticalOffset(scroller.VerticalOffset + 500);
            await Task.Delay(80);
        }
        await Task.Delay(2500);
        Capture(picture);
        Report($"    rolagem: {scroller.VerticalOffset:0} de {scroller.ScrollableHeight:0} · capas: {LogoCache.Posters?.Loaded} carregadas, " +
               $"{LogoCache.Posters?.Failures} falharam");
        scroller.ScrollToTop();
    }

    private async Task<VodDetails?> OpenDetailsAsync(BrowserViewModel browser, PosterItem item, string? picture)
    {
        var sw = Stopwatch.StartNew();
        await browser.OpenPosterCommand.ExecuteAsync(item);
        await WaitUntil(() => browser.Details is { IsLoading: false }, 15);
        var details = browser.Details;
        Report($"    abriu '{item.Title}' em {sw.ElapsedMilliseconds} ms");
        if (picture is not null)
        {
            await Task.Delay(1200); // poster and backdrop
            Capture(picture);
        }
        return details;
    }

    private async Task<bool> WaitPlayingAsync(BrowserViewModel browser, string what)
    {
        var sw = Stopwatch.StartNew();
        var ok = await WaitUntil(() => browser.IsVodPlaying && browser.Look is PlayerLook.Live or PlayerLook.Problem, 30);
        Report($"    {what}: {browser.Look} em {sw.ElapsedMilliseconds} ms · '{browser.VodNowTitle}' · {browser.StatusText} · {browser.MediaInfo} {browser.ProblemDetail}");
        return ok && browser.Look == PlayerLook.Live;
    }

    /// <summary>Posts two left clicks to the middle of the overlay window. Null when there is no overlay.</summary>
    private static async Task<bool?> DoubleClickOverlayAsync(BrowserView? view)
    {
        if (view?.OverlayWindow is not { } overlay) return null;
        var hwnd = new WindowInteropHelper(overlay).Handle;
        if (!GetClientRect(hwnd, out var rect)) return null;
        var point = (IntPtr)(((rect.Bottom / 2) << 16) | (rect.Right / 2 & 0xFFFF));
        const uint mouseMove = 0x0200, leftDown = 0x0201, leftUp = 0x0202;
        PostMessage(hwnd, mouseMove, IntPtr.Zero, point);
        for (var i = 0; i < 2; i++)
        {
            PostMessage(hwnd, leftDown, (IntPtr)1, point);
            PostMessage(hwnd, leftUp, IntPtr.Zero, point);
        }
        await Task.Delay(900);
        return true;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ClientRect
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool GetClientRect(IntPtr hwnd, out ClientRect rect);

    /// <summary>Scrolls the channel list like a user flicking through it, to see logos and stalls.</summary>
    private async Task ScrollTestAsync()
    {
        if (FindChild<BrowserView>(window) is not { } view || FindChild<ListBox>(view, "ChannelList") is not { } list) return;
        if (FindChild<ScrollViewer>(list) is not { } scroller) return;
        _step = "rolando a lista";
        for (var i = 0; i < 25; i++)
        {
            scroller.ScrollToVerticalOffset(scroller.VerticalOffset + 400);
            await Task.Delay(80);
        }
        await Task.Delay(2500);
        Capture("2-lista-rolada.png");
        Report($"rolagem: posição {scroller.VerticalOffset:0} de {scroller.ScrollableHeight:0}" +
               (LogoCache.Current is { } logos ? $" · logos até agora: {logos.Loaded} carregados, {logos.Failures} falharam" : ""));
    }

    /// <summary>Ticks every 20 ms on the UI thread; a late tick means the window was frozen that long.</summary>
    private void StartHeartbeat()
    {
        _lastBeat = _clock.ElapsedMilliseconds;
        _heartbeat = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(20) };
        _heartbeat.Tick += (_, _) =>
        {
            var now = _clock.ElapsedMilliseconds;
            var stall = now - _lastBeat - 20;
            var since = _lastBeat;
            var byCapture = _captures.Any(c => c.Start < now && c.End > since);
            if (!byCapture && stall > _worstStallMs)
            {
                _worstStallMs = stall;
                _worstStep = _step;
            }
            if (stall > 100) _report.Add($"    (tela parada {stall} ms até {DateTime.Now:HH:mm:ss.fff} durante: {(byCapture ? "captura de tela do teste" : _step)})");
            _lastBeat = now;
        };
        _heartbeat.Start();
    }

    private void Report(string line)
    {
        _step = "depois de: " + (line.Length > 50 ? line[..50] : line);
        _report.Add(line);
        Log.Info("autoteste: " + line);
    }

    private void Capture(string name)
    {
        var start = _clock.ElapsedMilliseconds;
        try { WindowCapture.SavePng(window, Path.Combine(dir, name)); }
        catch (Exception e) { Report($"captura {name} falhou: {e.Message}"); }
        _captures.Add((start, _clock.ElapsedMilliseconds));
    }

    private static async Task<bool> WaitUntil(Func<bool> condition, double seconds)
    {
        var end = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < end)
        {
            if (condition()) return true;
            await Task.Delay(100);
        }
        return condition();
    }

    private static T? FindChild<T>(DependencyObject parent, string? name = null) where T : FrameworkElement
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match && (name is null || match.Name == name)) return match;
            if (FindChild<T>(child, name) is { } deeper) return deeper;
        }
        return null;
    }
}
