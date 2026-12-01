using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using IptvPlayer.App.Services;
using IptvPlayer.Core;
using IptvPlayer.Core.Vod;
using IptvPlayer.Core.Xtream;

namespace IptvPlayer.App.ViewModels;

/// <summary>
/// Playing movies and episodes: start where it stopped, pause, seek, save the position every 15 s,
/// pick up again if the connection drops, and go on to the next episode at the end.
/// </summary>
public sealed partial class BrowserViewModel
{
    private static readonly TimeSpan VodNoAnswerTimeout = TimeSpan.FromSeconds(25);
    private static readonly TimeSpan SaveProgressEvery = TimeSpan.FromSeconds(15);
    private const int MaxVodRetries = 3;
    private const int NextEpisodeCountdown = 8;

    private DispatcherTimer _vodTimer = null!;
    private DispatcherTimer _vodWatchdog = null!;
    private DispatcherTimer _nextEpisodeTimer = null!;
    private VodPlayback? _vod;
    private int _vodRequest;
    private bool _vodStarted;
    private int _vodRetries;
    private DateTime _vodSavedUtc;
    private Series? _vodSeries;
    private SeriesDetails? _vodSeriesInfo;
    private Episode? _nextEpisode;
    private int _countdown;

    /// <summary>A movie or an episode is on the player (the grid and pages are out of the way).</summary>
    [ObservableProperty]
    private bool _isVodPlaying;

    partial void OnIsVodPlayingChanged(bool value) => OnPropertyChanged(nameof(IsVodPage));

    [ObservableProperty]
    private string? _vodNowTitle;

    [ObservableProperty]
    private string? _vodNowSubtitle;

    [ObservableProperty]
    private long _vodPositionMs;

    [ObservableProperty]
    private long _vodLengthMs;

    [ObservableProperty]
    private string _vodPositionText = "0:00";

    [ObservableProperty]
    private string _vodLengthText = "0:00";

    [ObservableProperty]
    private bool _isPaused;

    /// <summary>"Próximo: T1 · E4 · O Encontro", or null when there is none.</summary>
    [ObservableProperty]
    private string? _nextEpisodeText;

    /// <summary>"Próximo episódio em 5 s", during the countdown at the end of an episode.</summary>
    [ObservableProperty]
    private string? _upNextText;

    public bool HasNextEpisode => _nextEpisode is not null;

    /// <summary>While the time bar is being dragged, the player's clock does not move it.</summary>
    public bool IsSeeking { get; set; }

    private void InitVod()
    {
        _vodTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _vodTimer.Tick += (_, _) => OnVodTick();

        _vodWatchdog = new DispatcherTimer { Interval = VodNoAnswerTimeout };
        _vodWatchdog.Tick += async (_, _) =>
        {
            _vodWatchdog.Stop();
            if (_vodStarted || _vod is null) return;
            Log.Warn($"Vídeo sem resposta em {VodNoAnswerTimeout.TotalSeconds:0} s: {_vod.Title}");
            ShowVodProblem("O vídeo não respondeu.",
                $"O servidor não começou a mandar o vídeo em {VodNoAnswerTimeout.TotalSeconds:0} segundos. Tente de novo daqui a pouco.");
            await _player.StopAsync();
        };

        _nextEpisodeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _nextEpisodeTimer.Tick += (_, _) =>
        {
            _countdown--;
            if (_countdown > 0)
            {
                UpNextText = $"Próximo episódio em {_countdown} s";
                return;
            }
            _nextEpisodeTimer.Stop();
            PlayNextEpisode();
        };
    }

    private void StartMovie(Movie movie, long? resumeMs)
    {
        var info = _movieInfo.GetValueOrDefault(movie.StreamId);
        var playback = new VodPlayback(
            Key: WatchRules.MovieKey(movie.StreamId),
            Url: _client.MovieUrl(movie, info?.Extension),
            Title: movie.Name,
            Subtitle: Join(movie.Year?.ToString(System.Globalization.CultureInfo.InvariantCulture), VodText.Duration(info?.DurationSeconds)),
            PosterUrl: movie.PosterUrl ?? info?.PosterUrl,
            DurationHintMs: (info?.DurationSeconds ?? 0) * 1000L);
        _vodSeries = null;
        _vodSeriesInfo = null;
        _nextEpisode = null;
        StartVod(playback, resumeMs);
    }

    private void StartEpisode(Series series, Episode episode, SeriesDetails? info, long? resumeMs)
    {
        var playback = new VodPlayback(
            Key: WatchRules.EpisodeKey(episode.Id),
            Url: _client.EpisodeUrl(episode),
            Title: episode.Title,
            Subtitle: $"{series.Name} · {VodText.EpisodeCode(episode.Season, episode.Number)}",
            PosterUrl: series.PosterUrl ?? info?.PosterUrl,
            DurationHintMs: (episode.DurationSeconds ?? 0) * 1000L,
            SeriesId: series.SeriesId,
            SeriesName: series.Name,
            Season: episode.Season,
            Episode: episode.Number);
        _vodSeries = series;
        _vodSeriesInfo = info;
        _nextEpisode = NextAfter(info, episode);
        StartVod(playback, resumeMs);
    }

    private static Episode? NextAfter(SeriesDetails? info, Episode episode)
    {
        if (info is null) return null;
        var all = info.Seasons.SelectMany(s => s.Episodes).ToList();
        var index = all.FindIndex(e => e.Id == episode.Id);
        return index >= 0 && index + 1 < all.Count ? all[index + 1] : null;
    }

    private void StartVod(VodPlayback playback, long? startMs)
    {
        // One player: whatever live channel was on stops here.
        StopPlayerTimers();
        _playRequest = 0;
        _live = false;
        _reconnectAttempt = 0;
        if (NowPlaying is not null)
        {
            NowPlaying.IsPlaying = NowPlaying.IsLive = false;
            NowPlaying = null;
        }
        _nextEpisodeTimer.Stop();
        UpNextText = null;

        _vod = playback;
        _vodStarted = false;
        IsVodPlaying = true;
        IsPaused = false;
        VodNowTitle = playback.Title;
        VodNowSubtitle = playback.Subtitle;
        NextEpisodeText = _nextEpisode is { } next ? $"Próximo: {VodText.EpisodeCode(next.Season, next.Number)} · {next.Title}" : null;
        OnPropertyChanged(nameof(HasNextEpisode));
        VodPositionMs = startMs ?? 0;
        VodLengthMs = playback.DurationHintMs;
        UpdateVodTexts();

        MediaInfo = null;
        ProblemTitle = null;
        ProblemDetail = null;
        Look = PlayerLook.Loading;
        StatusText = startMs is > 0 ? $"Continuando de {VodText.Clock(startMs.Value)}…" : "Abrindo…";
        CanStop = true;
        _vodSavedUtc = DateTime.UtcNow;
        _vodRequest = _player.Play(playback.Url, startMs is > 0 ? startMs.Value / 1000.0 : null);
        _vodWatchdog.Stop();
        _vodWatchdog.Start();
        _vodTimer.Start();
        Log.Info($"Abrindo {(playback.SeriesId is null ? "filme" : "episódio")}: {playback.Title}" +
                 (startMs is > 0 ? $" (de {VodText.Clock(startMs.Value)})" : ""));
    }

    private void OnVodState(int request, PlayerState state, string? detail)
    {
        if (request != _vodRequest || _vod is null) return;
        switch (state)
        {
            case PlayerState.Opening:
                if (!_vodStarted) StatusText = "Abrindo…";
                break;

            case PlayerState.Buffering:
                if (!_vodStarted) StatusText = detail == "0%" ? "Abrindo…" : $"Carregando {detail}";
                break;

            case PlayerState.Playing when detail is not null && !_vodStarted:
                IsVideoVisible = true;
                StatusText = "Carregando…";
                break;

            case PlayerState.Playing:
                IsPaused = false;
                IsVideoVisible = true;
                Look = PlayerLook.Live;
                StatusText = "Tocando";
                _player.Volume = Volume;
                if (!_vodStarted)
                {
                    _vodStarted = true;
                    _vodRetries = 0;
                    _vodWatchdog.Stop();
                    Log.Info($"Tocando: {_vod.Title}");
                    _ = ShowVodMediaInfoAsync(request);
                    _ = ApplySavedAudioForAsync(request, VodMediaId());
                }
                break;

            case PlayerState.Paused:
                IsPaused = true;
                break;

            case PlayerState.Ended when _vodStarted && !LooksLikeADrop():
                OnVodFinished();
                break;

            case PlayerState.Ended:
            case PlayerState.Error:
                if (_vodStarted && _vodRetries < MaxVodRetries)
                {
                    // The connection dropped in the middle: open again where it was.
                    _vodRetries++;
                    var at = VodPositionMs;
                    Log.Warn($"{_vod.Title}: caiu em {VodText.Clock(at)} ({detail ?? "sem detalhe"}); tentativa {_vodRetries} de {MaxVodRetries}");
                    SaveVodProgress();
                    StartVod(_vod, at > 0 ? at : null);
                    if (IsFullScreen) ShowOsd($"Reconectando… (tentativa {_vodRetries} de {MaxVodRetries})");
                    break;
                }
                SaveVodProgress();
                Log.Warn($"Erro ao tocar {_vod.Title} (causa: {detail ?? "não informada"})");
                var problem = Display.VodProblem(detail);
                ShowVodProblem(problem.Title, problem.Detail);
                _ = _player.StopAsync();
                break;
        }
    }

    /// <summary>VLC reports "ended" also when the connection closes early; a movie does not end an hour early.</summary>
    private bool LooksLikeADrop()
    {
        var length = Math.Max(VodLengthMs, _player.LengthMs);
        var position = Math.Max(VodPositionMs, _player.TimeMs);
        return length > 0 && position < length - 30_000;
    }

    private void OnVodTick()
    {
        if (_vod is null || !_vodStarted) return;
        var length = _player.LengthMs;
        if (length > 0) VodLengthMs = length;
        if (!IsSeeking) VodPositionMs = _player.TimeMs;
        UpdateVodTexts();
        if (!IsPaused && DateTime.UtcNow - _vodSavedUtc > SaveProgressEvery) SaveVodProgress();
    }

    private void UpdateVodTexts()
    {
        VodPositionText = VodText.Clock(VodPositionMs);
        VodLengthText = VodLengthMs > 0 ? VodText.Clock(VodLengthMs) : "--:--";
    }

    /// <summary>Writes how far it went (also on pause, stop, error and closing the app).</summary>
    private void SaveVodProgress(bool finished = false)
    {
        if (_vod is null || !_vodStarted) return;
        var length = VodLengthMs > 0 ? VodLengthMs : _vod.DurationHintMs;
        var position = finished ? length : VodPositionMs;
        if (position <= 0) return;
        _profile.SetProgress(_vod.Key, new WatchState
        {
            PositionMs = position,
            DurationMs = length,
            At = DateTimeOffset.Now,
            Finished = finished || WatchRules.IsFinished(position, length),
            Title = _vod.Title,
            PosterUrl = _vod.PosterUrl,
            SeriesId = _vod.SeriesId,
            SeriesName = _vod.SeriesName,
            Season = _vod.Season,
            Episode = _vod.Episode,
            IsLastEpisode = _vod.SeriesId is not null && _vodSeriesInfo is not null && _nextEpisode is null,
        });
        _vodSavedUtc = DateTime.UtcNow;
        SaveProfileSoon();
    }

    private void OnVodFinished()
    {
        _vodTimer.Stop();
        SaveVodProgress(finished: true);
        Log.Info($"Terminou: {_vod?.Title}");
        // Without the automatic next episode, it goes back to the series page, where "Assistir" is the next one.
        if (_nextEpisode is not null && _vodSeries is not null && Env.Settings.Current.AutoNextEpisode)
        {
            _countdown = NextEpisodeCountdown;
            UpNextText = $"Próximo episódio em {_countdown} s";
            _nextEpisodeTimer.Start();
            return;
        }
        _ = StopVodAsync();
    }

    private void PlayNextEpisode()
    {
        if (_nextEpisode is not { } next || _vodSeries is not { } series) return;
        SaveVodProgress();
        StartEpisode(series, next, _vodSeriesInfo, WatchRules.ResumeAt(_profile.Progress(WatchRules.EpisodeKey(next.Id))));
        if (IsFullScreen) ShowOsd($"{VodText.EpisodeCode(next.Season, next.Number)} · {next.Title}");
    }

    private void ShowVodProblem(string title, string detail)
    {
        _vodTimer.Stop();
        _vodWatchdog.Stop();
        _nextEpisodeTimer.Stop();
        UpNextText = null;
        CanStop = false;
        IsVideoVisible = false;
        MediaInfo = null;
        Look = PlayerLook.Problem;
        StatusText = title;
        ProblemTitle = title;
        ProblemDetail = detail;
        if (IsFullScreen) ShowOsd(title);
    }

    /// <summary>Leaves the player and goes back to the page of the movie or series (or the grid).</summary>
    public async Task StopVodAsync()
    {
        if (!IsVodPlaying) return;
        SaveVodProgress();
        _vodTimer.Stop();
        _vodWatchdog.Stop();
        _nextEpisodeTimer.Stop();
        _vodRequest = 0;
        _vodStarted = false;
        _vod = null;
        UpNextText = null;
        IsFullScreen = false;
        // Stop first, then hide the video: hiding it while VLC still draws freezes the window a moment.
        await _player.StopAsync();
        IsVodPlaying = false;
        IsPaused = false;
        Look = PlayerLook.Idle;
        IsVideoVisible = false;
        CanStop = false;
        MediaInfo = null;
        ProblemTitle = null;
        StatusText = "Escolha um canal na lista.";
        RefreshVodProgressViews();
    }

    [RelayCommand]
    private Task BackFromVodAsync() => StopVodAsync();

    [RelayCommand]
    private async Task TogglePauseAsync()
    {
        if (!_vodStarted) return;
        var pause = !IsPaused;
        IsPaused = pause;
        await _player.SetPauseAsync(pause);
        if (pause) SaveVodProgress();
        if (IsFullScreen) ShowOsd(pause ? "Pausado" : "Tocando");
    }

    [RelayCommand]
    private Task RewindAsync() => SeekByAsync(-10);

    [RelayCommand]
    private Task ForwardAsync() => SeekByAsync(+30);

    [RelayCommand]
    private void NextEpisode()
    {
        _nextEpisodeTimer.Stop();
        UpNextText = null;
        PlayNextEpisode();
    }

    public Task SeekByAsync(int seconds)
    {
        if (!_vodStarted) return Task.CompletedTask;
        var target = Math.Clamp(VodPositionMs + seconds * 1000L, 0, Math.Max(0, VodLengthMs - 1000));
        if (IsFullScreen) ShowOsd($"{(seconds < 0 ? "−" : "+")}{Math.Abs(seconds)} s · {VodText.Clock(target)}");
        return SeekToAsync(target);
    }

    public async Task SeekToAsync(long ms)
    {
        if (!_vodStarted) return;
        VodPositionMs = ms;
        UpdateVodTexts();
        await _player.SeekAsync(ms);
    }

    private long VodMediaId() =>
        _vod is { Key.Length: > 1 } v && long.TryParse(v.Key[1..], out var id) ? id : 0;

    /// <summary>The picture size is only known once the first frames are decoded, so ask a few times.</summary>
    private async Task ShowVodMediaInfoAsync(int request)
    {
        for (var attempt = 0; attempt < 4; attempt++)
        {
            await Task.Delay(attempt == 0 ? 700 : 1500);
            if (request != _vodRequest) return;
            var info = await _player.DescribeCurrentAsync();
            if (request != _vodRequest) return;
            MediaInfo = info?.Text;
            if (info is { HasSize: true } or { HasVideo: false }) return;
        }
    }

    /// <summary>The audio track picked last time for this movie or episode, put back.</summary>
    private async Task ApplySavedAudioForAsync(int request, long mediaId)
    {
        if (mediaId == 0 || !_profile.AudioTracks.TryGetValue(mediaId, out var wanted)) return;
        await Task.Delay(1200);
        if (request != _vodRequest) return;
        var tracks = await _player.AudioTracksAsync();
        var match = tracks.FirstOrDefault(t => t.Name == wanted);
        if (match.Name is null || match.IsCurrent || request != _vodRequest) return;
        await _player.SetAudioTrackAsync(match.Id);
        Log.Info($"Áudio lembrado para {_vod?.Title}: {Display.TrackLabel(wanted)}");
    }
}
