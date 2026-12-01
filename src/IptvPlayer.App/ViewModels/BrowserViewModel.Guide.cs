using System.Diagnostics;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using IptvPlayer.App.Services;
using IptvPlayer.Core;
using IptvPlayer.Core.Epg;
using IptvPlayer.Core.Xtream;

namespace IptvPlayer.App.ViewModels;

/// <summary>
/// The programme guide: the account's XMLTV guide (saved on disk and downloaded again when it gets
/// old), what is on now in each row, and the programme and schedule of the channel on the player.
/// A channel the XMLTV guide does not have gets the panel's own guide when it is opened.
/// </summary>
public sealed partial class BrowserViewModel
{
    private static readonly TimeSpan GuideRetryAfterFailure = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan ScheduleBack = TimeSpan.FromHours(3);
    private static readonly TimeSpan ScheduleAhead = TimeSpan.FromDays(2);
    private static readonly Lazy<HttpClient> GuideHttp = new(Http.CreateForGuide);

    private DispatcherTimer _guideTimer = null!;
    private TvGuide? _guide;
    private bool _guideBusy;
    private DateTime _guideFailedUtc = DateTime.MinValue;
    private bool _online; // the last list download worked: the provider is answering
    private readonly Dictionary<long, (DateTimeOffset Fetched, IReadOnlyList<Programme> List)> _panelGuides = [];
    private IReadOnlyList<Programme> _playingProgrammes = [];
    private Programme? _playingNow;
    private CancellationTokenSource? _playingGuideCts;
    private CancellationTokenSource? _descriptionCts;

    /// <summary>The guide in use, or null. For the self-test and diagnostics.</summary>
    public TvGuide? Guide => _guide;

    /// <summary>Small text in the top bar: when the guide was updated, or what is happening to it.</summary>
    [ObservableProperty]
    private string? _guideStatus;

    [ObservableProperty]
    private bool _isGuideBusy;

    // What is on the channel on the player.
    [ObservableProperty]
    private string? _programmeTitle;

    [ObservableProperty]
    private string? _programmeTime;

    [ObservableProperty]
    private string? _programmeLeft;

    [ObservableProperty]
    private double _programmeProgress;

    [ObservableProperty]
    private string? _programmeDescription;

    [ObservableProperty]
    private string? _nextProgrammeText;

    /// <summary>Why there is no programme to show ("Sem programação para este canal."), or null.</summary>
    [ObservableProperty]
    private string? _programmeMessage;

    /// <summary>The schedule of the channel on the player: day headers and programmes.</summary>
    [ObservableProperty]
    private IReadOnlyList<ScheduleRow> _scheduleRows = [];

    public bool HasProgramme => ProgrammeTitle is not null;

    partial void OnProgrammeTitleChanged(string? value) => OnPropertyChanged(nameof(HasProgramme));

    private void InitGuide()
    {
        _guideTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _guideTimer.Tick += (_, _) =>
        {
            RefreshGuideTimes();
            if (ShouldDownloadGuide()) _ = DownloadGuideAsync(force: false);
        };
        _guideTimer.Start();
    }

    private void StopGuide()
    {
        _guideTimer.Stop();
        _playingGuideCts?.Cancel();
        _descriptionCts?.Cancel();
    }

    /// <summary>The guide saved on disk, if there is one and none is loaded yet. No network.</summary>
    private async Task LoadSavedGuideAsync()
    {
        if (_guide is not null) return;
        var store = _data.Guide;
        var clock = Stopwatch.StartNew();
        TvGuide? saved;
        try
        {
            saved = await Task.Run(store.LoadNewest);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Warn("Não consegui abrir a pasta do guia", e);
            return;
        }
        if (saved is null || _guide is not null) return;

        Log.Info($"Guia do disco: {saved.ChannelCount} canais, {saved.ProgrammeCount} programas, " +
                 $"de {saved.FetchedAt.ToLocalTime():dd/MM HH:mm}, aberto em {clock.ElapsedMilliseconds} ms");
        ApplyGuide(saved);
        GuideStatus = $"Guia de {When(saved.FetchedAt)}";
    }

    /// <summary>After a list download worked: the saved guide first, then a new one if it is old.</summary>
    private async Task StartGuideAsync()
    {
        await LoadSavedGuideAsync();
        await DownloadGuideAsync(force: false);
    }

    private bool ShouldDownloadGuide() =>
        _online && !_guideBusy && _catalog.Channels.Count > 0
        && (_guide is null || _guide.IsStale(DateTimeOffset.Now))
        && DateTime.UtcNow - _guideFailedUtc > GuideRetryAfterFailure;

    private async Task DownloadGuideAsync(bool force)
    {
        if (_guideBusy || _catalog.Channels.Count == 0) return;
        if (!force && !ShouldDownloadGuide()) return;

        _guideBusy = true;
        IsGuideBusy = true;
        GuideStatus = "Baixando o guia de programação…";
        var clock = Stopwatch.StartNew();
        try
        {
            var progress = new Progress<GuideProgress>(p => GuideStatus = p.Building
                ? string.Format(PtBr, "Montando o guia… {0:N0} programas", p.Programmes)
                : string.Format(PtBr, "Baixando o guia… {0:0} MB", p.Bytes / 1048576.0));
            var channels = _catalog.Channels;
            var account = _client.Account;
            var store = _data.Guide;
            using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(10));
            var guide = await Task.Run(() => GuideDownloader.DownloadAsync(
                GuideHttp.Value, account, channels, store, DateTimeOffset.Now, progress, cts.Token));

            Log.Info($"Guia baixado: {guide.ChannelCount} canais, {guide.ProgrammeCount} programas em {clock.ElapsedMilliseconds} ms");
            _guideFailedUtc = DateTime.MinValue;
            ApplyGuide(guide);
            GuideStatus = $"Guia atualizado às {DateTime.Now:HH:mm}";
        }
        catch (Exception e) when (e is EpgException or OperationCanceledException or IOException or UnauthorizedAccessException)
        {
            _guideFailedUtc = DateTime.UtcNow;
            var message = e switch
            {
                EpgException => e.Message,
                OperationCanceledException => "O guia de programação demorou demais para chegar.",
                _ => "Não consegui guardar o guia de programação no computador.",
            };
            Log.Warn("Falha ao baixar o guia", e);
            GuideStatus = _guide is null
                ? $"Sem guia: {message}"
                : $"{message.TrimEnd('.')}. Usando o guia de {When(_guide.FetchedAt)}.";
        }
        finally
        {
            _guideBusy = false;
            IsGuideBusy = false;
        }
    }

    /// <summary>The correction the user set for this account's guide (Configurações → Guia).</summary>
    private TimeSpan GuideShift => TimeSpan.FromMinutes(_profile.GuideShiftMinutes);

    private void ApplyGuide(TvGuide guide)
    {
        _guide = guide.WithShift(GuideShift);
        OnPropertyChanged(nameof(Guide));
        ApplyGuideTo(Channels);
        _ = LoadPlayingGuideAsync(NowPlaying); // the channel on the player may be in the guide now
    }

    partial void OnChannelsChanged(IReadOnlyList<ChannelItem> value) => ApplyGuideTo(value);

    private void ApplyGuideTo(IReadOnlyList<ChannelItem> items)
    {
        var now = DateTimeOffset.Now;
        foreach (var item in items) UpdateRow(item, now);
    }

    /// <summary>Every 30 s: progress bars, "faltam N min", and the next programme when one ends.</summary>
    private void RefreshGuideTimes()
    {
        var now = DateTimeOffset.Now;
        foreach (var item in Channels) UpdateRow(item, now);
        UpdatePlayingProgramme(now);
    }

    private void UpdateRow(ChannelItem item, DateTimeOffset now)
    {
        if (_guide is { } guide && guide.Covers(item.Channel))
        {
            var (current, next) = guide.NowAndNext(item.Channel, now);
            item.SetGuide(current, next, now);
        }
        else if (_panelGuides.TryGetValue(item.Channel.StreamId, out var panel) && panel.List.Count > 0)
        {
            var (current, next) = Schedule.NowAndNext(panel.List, now);
            item.SetGuide(current, next, now);
        }
        else
        {
            item.SetGuide(null, null, now);
        }
    }

    // ---- The channel on the player -----------------------------------------------------------

    partial void OnNowPlayingChanged(ChannelItem? value) => _ = LoadPlayingGuideAsync(value);

    private async Task LoadPlayingGuideAsync(ChannelItem? item)
    {
        _playingGuideCts?.Cancel();
        var cts = _playingGuideCts = new CancellationTokenSource();
        if (item is null)
        {
            SetPlayingProgrammes([]);
            return;
        }

        var now = DateTimeOffset.Now;
        if (_guide is { } guide && guide.Covers(item.Channel))
        {
            SetPlayingProgrammes(guide.Between(item.Channel, now - ScheduleBack, now + ScheduleAhead));
            return;
        }

        var id = item.Channel.StreamId;
        if (_panelGuides.TryGetValue(id, out var cached) && IsFresh(cached, now))
        {
            SetPlayingProgrammes(cached.List);
            return;
        }

        SetPlayingProgrammes([]);
        ProgrammeMessage = "Buscando a programação…";
        IReadOnlyList<Programme> list;
        try
        {
            var offset = _account?.ServerUtcOffset;
            var clock = Stopwatch.StartNew();
            list = await Task.Run(() => _client.GetChannelGuideAsync(id, offset, cts.Token), cts.Token);
            Log.Info($"Guia do painel para {item.Name}: {list.Count} programas em {clock.ElapsedMilliseconds} ms");
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (XtreamException e)
        {
            Log.Warn($"Guia do painel não veio para {item.Name}", e);
            list = [];
        }

        list = Schedule.Shifted(list, GuideShift); // the correction in force now, also if it changed meanwhile
        _panelGuides[id] = (now, list);
        if (cts.IsCancellationRequested || NowPlaying?.Channel.StreamId != id) return;
        SetPlayingProgrammes(list);
        UpdateRow(item, DateTimeOffset.Now);
    }

    /// <summary>Panel guides are asked again after a while, or sooner when they are about to run out.</summary>
    private static bool IsFresh((DateTimeOffset Fetched, IReadOnlyList<Programme> List) entry, DateTimeOffset now) =>
        entry.List.Count == 0
            ? now - entry.Fetched < TimeSpan.FromMinutes(10)
            : now - entry.Fetched < TimeSpan.FromHours(2) && entry.List[^1].Stop > now + TimeSpan.FromHours(1);

    private void SetPlayingProgrammes(IReadOnlyList<Programme> programmes)
    {
        _playingProgrammes = programmes;
        _playingNow = null;
        var now = DateTimeOffset.Now;
        ScheduleRows = BuildScheduleRows(programmes, now);
        UpdatePlayingProgramme(now, force: true);
    }

    private void UpdatePlayingProgramme(DateTimeOffset now, bool force = false)
    {
        var (current, next) = Schedule.NowAndNext(_playingProgrammes, now);
        if (force || current != _playingNow)
        {
            _playingNow = current;
            ProgrammeTitle = current?.Title;
            ProgrammeTime = current is null ? null : EpgText.Range(current);
            ProgrammeDescription = null;
            if (current is not null) _ = LoadDescriptionAsync(current);
            foreach (var row in ScheduleRows) row.Refresh(now);
        }
        ProgrammeLeft = current is null ? null : EpgText.Remaining(current.Remaining(now));
        ProgrammeProgress = current is null ? 0 : Math.Round(current.Progress(now), 3);
        NextProgrammeText = next is null ? null : $"{EpgText.Clock(next.Start)}  {next.Title}";
        ProgrammeMessage = NowPlaying is null ? null
            : _playingProgrammes.Count == 0 ? "Sem programação para este canal."
            : current is null ? "Nenhum programa neste horário."
            : null;
    }

    private async Task LoadDescriptionAsync(Programme programme)
    {
        _descriptionCts?.Cancel();
        var cts = _descriptionCts = new CancellationTokenSource();
        string? text;
        try
        {
            text = await Task.Run(() => programme.GetDescriptionAsync(cts.Token), cts.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        if (!cts.IsCancellationRequested && programme == _playingNow) ProgrammeDescription = text;
    }

    private static List<ScheduleRow> BuildScheduleRows(IReadOnlyList<Programme> programmes, DateTimeOffset now)
    {
        var rows = new List<ScheduleRow>();
        var today = EpgText.LocalDay(now);
        DateOnly? day = null;
        foreach (var p in programmes)
        {
            if (p.Stop <= now - ScheduleBack) continue;
            if (p.Start >= now + ScheduleAhead) break;
            var d = EpgText.LocalDay(p.Start);
            if (d < today) d = today; // started yesterday, still on: it belongs to today's list
            if (day != d)
            {
                rows.Add(ScheduleRow.ForDay(DayLabel(d, today).ToUpper(PtBr), d));
                day = d;
            }
            rows.Add(ScheduleRow.ForProgramme(p, now));
        }
        return rows;
    }

    /// <summary>"Hoje", "Amanhã · dom., 29/11", "seg., 30/11".</summary>
    private static string DayLabel(DateOnly day, DateOnly today)
    {
        var label = EpgText.Day(day, today);
        return day == today.AddDays(1) ? $"{label} · {day.ToString("ddd, dd/MM", PtBr)}" : label;
    }
}
