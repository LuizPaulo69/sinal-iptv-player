using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using IptvPlayer.App.Services;
using IptvPlayer.Core;
using IptvPlayer.Core.Xtream;

namespace IptvPlayer.App.ViewModels;

public enum PlayerLook
{
    Idle,
    Loading,
    Live,
    Problem,
}

/// <summary>
/// The player side of the main screen: opening channels (with the TS/HLS fallback), errors, automatic
/// reconnection, audio and subtitle tracks, full screen and zapping.
/// </summary>
public sealed partial class BrowserViewModel
{
    private static readonly TimeSpan ZapDelay = TimeSpan.FromMilliseconds(300);
    private static readonly TimeSpan SlowAfter = TimeSpan.FromSeconds(6);
    private static readonly TimeSpan NoAnswerTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan DoubleStartWindow = TimeSpan.FromMilliseconds(1500);
    private static readonly TimeSpan[] ReconnectDelays =
        [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(8)];

    /// <summary>A live channel whose playback clock has not moved for this long is treated as dropped.</summary>
    private const long FrozenAfterMs = 8_000;

    private DispatcherTimer _zapTimer = null!;
    private DispatcherTimer _slowTimer = null!;
    private DispatcherTimer _watchdog = null!;
    private DispatcherTimer _reconnectTimer = null!;
    private DispatcherTimer _frozenTimer = null!;
    private DispatcherTimer _osdTimer = null!;
    private IReadOnlyList<string> _allowedFormats = [];
    private string _preferredExtension = "ts";
    private int _playRequest; // id of the stream this screen is waiting on; 0 = none
    private string _currentExtension = "ts";
    private bool _isRetryInOtherFormat;
    private DateTime _playStartedUtc;
    private bool _live;
    private int _reconnectAttempt; // > 0 while bringing back a channel that was on air

    /// <summary>Reconnection attempts made since the app opened (diagnostics and self-test).</summary>
    public int ReconnectAttemptsTotal { get; private set; }

    private void InitPlayer()
    {
        _zapTimer = new DispatcherTimer { Interval = ZapDelay };
        _zapTimer.Tick += (_, _) =>
        {
            _zapTimer.Stop();
            if (SelectedChannel is { } ch) Play(ch);
        };

        _slowTimer = new DispatcherTimer { Interval = SlowAfter };
        _slowTimer.Tick += (_, _) =>
        {
            _slowTimer.Stop();
            if (!_live && Look == PlayerLook.Loading) StatusText = "O servidor está demorando para responder…";
        };

        _watchdog = new DispatcherTimer { Interval = NoAnswerTimeout };
        _watchdog.Tick += async (_, _) =>
        {
            _watchdog.Stop();
            if (_live || NowPlaying is null) return;
            Log.Warn($"Canal sem resposta em {NoAnswerTimeout.TotalSeconds:0} s: {NowPlaying.Name}");
            if (_reconnectAttempt > 0)
            {
                LostSignal("a tentativa não respondeu");
            }
            else
            {
                ShowProblem("O canal não respondeu.",
                    $"O servidor não começou a transmitir em {NoAnswerTimeout.TotalSeconds:0} segundos. " +
                    "Ele pode estar fora do ar agora. Tente de novo ou escolha outro.");
            }
            await _player.StopAsync(); // frees the connection, so it does not count as a screen in use
        };

        _reconnectTimer = new DispatcherTimer();
        _reconnectTimer.Tick += (_, _) =>
        {
            _reconnectTimer.Stop();
            if (NowPlaying is { } item) StartPlayback(item, null);
        };

        _frozenTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _frozenTimer.Tick += (_, _) =>
        {
            if (!_live) return;
            var quiet = _player.MillisecondsSinceProgress;
            if (quiet > FrozenAfterMs) LostSignal($"a imagem parou há {quiet / 1000} s");
        };

        _osdTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _osdTimer.Tick += (_, _) =>
        {
            _osdTimer.Stop();
            OsdText = null;
        };

        // Straight to the fields: the saved values must not be saved back as a change.
#pragma warning disable MVVMTK0034
        _volume = Math.Clamp(_profile.Volume, 0, 100);
        _isMuted = _profile.Muted;
        _player.Volume = _volume;
        _player.Mute = _isMuted;
#pragma warning restore MVVMTK0034
        _player.StateChanged += OnPlayerState;
    }

    private void SetFormats(AccountInfo? account)
    {
        _allowedFormats = account?.AllowedOutputFormats ?? [];
        _preferredExtension = account is null ? "ts" : XtreamClient.PickLiveExtension(account);
    }

    private void StopPlayerTimers()
    {
        _zapTimer.Stop();
        _slowTimer.Stop();
        _watchdog.Stop();
        _reconnectTimer.Stop();
        _frozenTimer.Stop();
    }

    // ---- State shown on screen -----------------------------------------------------------------

    [ObservableProperty]
    private ChannelItem? _nowPlaying;

    [ObservableProperty]
    private PlayerLook _look = PlayerLook.Idle;

    [ObservableProperty]
    private string _statusText = "Escolha um canal na lista.";

    [ObservableProperty]
    private string? _problemTitle;

    [ObservableProperty]
    private string? _problemDetail;

    [ObservableProperty]
    private string? _mediaInfo;

    [ObservableProperty]
    private bool _isVideoVisible;

    [ObservableProperty]
    private bool _canStop;

    [ObservableProperty]
    private int _volume = 80;

    [ObservableProperty]
    private bool _isMuted;

    [ObservableProperty]
    private bool _isFullScreen;

    /// <summary>Short message over the video in full screen (channel changed, volume, track picked).</summary>
    [ObservableProperty]
    private string? _osdText;

    /// <summary>The message over the video shows only in full screen.</summary>
    public bool IsOsdVisible => IsFullScreen && OsdText is not null;

    partial void OnOsdTextChanged(string? value) => OnPropertyChanged(nameof(IsOsdVisible));

    partial void OnIsFullScreenChanged(bool value)
    {
        OnPropertyChanged(nameof(IsOsdVisible));
        if (!value) OsdText = null;
    }

    partial void OnVolumeChanged(int value)
    {
        _player.Volume = value;
        _profile.Volume = value;
        SaveProfileSoon();
    }

    partial void OnIsMutedChanged(bool value)
    {
        _player.Mute = value;
        _profile.Muted = value;
        SaveProfileSoon();
    }

    // ---- Commands ------------------------------------------------------------------------------

    partial void OnSelectedChannelChanged(ChannelItem? value)
    {
        _zapTimer.Stop();
        if (value is null) return;
        // Coming back to a list that has the channel on air re-selects it; do not restart it.
        if (value.Channel.StreamId == NowPlaying?.Channel.StreamId && CanStop) return;
        _zapTimer.Start();
    }

    /// <summary>Double-click or Enter: play now, even if it is the channel already selected.</summary>
    [RelayCommand]
    private void PlayChannel(ChannelItem? item)
    {
        _zapTimer.Stop();
        if (item is null) return;
        // The first click of a double-click already started this channel a moment ago (it may be on air
        // or may have failed by now); starting it again would just repeat the same requests to the
        // provider. The "Tentar de novo" button is not affected.
        if (ReferenceEquals(item, NowPlaying) && DateTime.UtcNow - _playStartedUtc < DoubleStartWindow) return;
        Play(item);
    }

    [RelayCommand]
    private void Retry()
    {
        if (IsVodPlaying && _vod is { } vod)
        {
            _vodRetries = 0;
            StartVod(vod, VodPositionMs > 0 ? VodPositionMs : null);
            return;
        }
        if (NowPlaying is { } item) Play(item);
    }

    [RelayCommand]
    private async Task StopAsync()
    {
        StopPlayerTimers();
        _playRequest = 0;
        _reconnectAttempt = 0;
        _live = false;
        CanStop = false;
        IsVideoVisible = false;
        MediaInfo = null;
        Look = PlayerLook.Idle;
        if (NowPlaying is not null) NowPlaying.IsLive = false;
        StatusText = NowPlaying is null ? "Escolha um canal na lista." : "Parado. Clique duas vezes no canal para voltar.";
        ProblemTitle = null;
        await _player.StopAsync();
    }

    [RelayCommand]
    private void ToggleMute()
    {
        IsMuted = !IsMuted;
        if (IsFullScreen) ShowOsd(IsMuted ? "Sem som" : $"Som ligado · {Volume}%");
    }

    [RelayCommand]
    private void VolumeUp() => ChangeVolume(+5);

    [RelayCommand]
    private void VolumeDown() => ChangeVolume(-5);

    private void ChangeVolume(int delta)
    {
        Volume = Math.Clamp(Volume + delta, 0, 100);
        if (IsMuted && delta > 0) IsMuted = false;
        if (IsFullScreen) ShowOsd($"Volume {Volume}%");
    }

    [RelayCommand]
    private void ToggleFullScreen()
    {
        if (IsVodPage) return; // the poster grid has no picture to enlarge
        IsFullScreen = !IsFullScreen;
    }

    [RelayCommand]
    private void ExitFullScreen() => IsFullScreen = false;

    [RelayCommand]
    private void NextChannel() => ZapBy(+1);

    [RelayCommand]
    private void PreviousChannel() => ZapBy(-1);

    /// <summary>Moves to the next/previous channel of the list on screen (wrapping around).</summary>
    public void ZapBy(int delta)
    {
        if (IsVodPlaying || IsVodSection) return;
        var list = Channels;
        if (list.Count == 0) return;
        var current = SelectedChannel ?? NowPlaying;
        var index = -1;
        if (current is not null)
        {
            for (var i = 0; i < list.Count; i++)
            {
                if (list[i].Channel.StreamId != current.Channel.StreamId) continue;
                index = i;
                break;
            }
        }
        var next = index < 0 ? (delta > 0 ? 0 : list.Count - 1) : ((index + delta) % list.Count + list.Count) % list.Count;
        var target = list[next];
        SelectedChannel = target; // the zap delay plays it, so fast presses skip the channels in between
        if (!ReferenceEquals(target, NowPlaying)) StatusText = "Trocando de canal…";
        ShowOsd($"{target.NumberText}  {target.Name}".Trim());
    }

    private void ShowOsd(string text)
    {
        OsdText = text;
        _osdTimer.Stop();
        _osdTimer.Start();
    }

    // ---- Playing -------------------------------------------------------------------------------

    /// <summary>A channel chosen by the user: starts fresh (no reconnection in progress).</summary>
    private void Play(ChannelItem item)
    {
        _reconnectTimer.Stop();
        _reconnectAttempt = 0;
        StartPlayback(item, null);
    }

    /// <param name="extension">Set only when retrying a channel in the other format.</param>
    private void StartPlayback(ChannelItem item, string? extension)
    {
        _isRetryInOtherFormat = extension is not null;
        _currentExtension = extension
            ?? (_profile.Formats.TryGetValue(item.Channel.StreamId, out var known) ? known : _preferredExtension);

        if (NowPlaying is not null && !ReferenceEquals(NowPlaying, item)) NowPlaying.IsPlaying = NowPlaying.IsLive = false;
        NowPlaying = item;
        item.IsPlaying = true;
        item.IsLive = false;

        // When zapping, the video area stays up (black until the new picture arrives) and the
        // progress shows in the bar below. Hiding it would freeze the window for a moment: Windows
        // makes the hide wait until VLC's own video window answers.
        _live = false;
        _frozenTimer.Stop();
        CanStop = true;
        MediaInfo = null;
        ProblemTitle = null;
        ProblemDetail = null;
        Look = PlayerLook.Loading;
        StatusText = _reconnectAttempt > 0
            ? $"Reconectando… (tentativa {_reconnectAttempt} de {ReconnectDelays.Length})"
            : "Conectando…";

        _playStartedUtc = DateTime.UtcNow;
        _slowTimer.Stop();
        _slowTimer.Start();
        _watchdog.Stop();
        _watchdog.Start();
        _playRequest = _player.Play(_client.LiveStreamUrl(item.Channel, _currentExtension));
    }

    /// <summary>
    /// Some providers serve a channel only as HLS (m3u8) and answer 404 to its TS link, or the other
    /// way round. When a channel fails before showing any picture, try the other format once; the
    /// format that works is remembered for that channel.
    /// </summary>
    private bool TryOtherFormat(string reason)
    {
        if (_live || _isRetryInOtherFormat || NowPlaying is null) return false;
        var other = _currentExtension == "ts" ? "m3u8" : "ts";
        if (_allowedFormats.Count > 0 && !_allowedFormats.Contains(other, StringComparer.OrdinalIgnoreCase)) return false;

        Log.Info($"{NowPlaying.Name}: .{_currentExtension} falhou ({reason}); tentando .{other}");
        StartPlayback(NowPlaying, other);
        return true;
    }

    /// <summary>
    /// A channel that was on air dropped, froze or failed: try to bring it back a few times, waiting a
    /// bit longer each time (the provider may still count the dead connection as a screen in use).
    /// </summary>
    private void LostSignal(string reason)
    {
        if (NowPlaying is null) return;
        _frozenTimer.Stop();
        _watchdog.Stop();
        _slowTimer.Stop();
        _playRequest = 0; // whatever the dead stream still says no longer matters
        _live = false;
        NowPlaying.IsLive = false;

        if (_reconnectAttempt >= ReconnectDelays.Length)
        {
            Log.Warn($"{NowPlaying.Name}: não voltou depois de {ReconnectDelays.Length} tentativas ({reason})");
            _reconnectAttempt = 0;
            ShowProblem("A transmissão caiu e não voltou.",
                $"Tentei reconectar {ReconnectDelays.Length} vezes sem sucesso. O canal pode ter saído do ar. " +
                "Tente de novo daqui a pouco ou escolha outro.");
            _ = _player.StopAsync();
            return;
        }

        var delay = ReconnectDelays[_reconnectAttempt];
        _reconnectAttempt++;
        ReconnectAttemptsTotal++;
        Log.Warn($"{NowPlaying.Name}: {reason}; reconectando (tentativa {_reconnectAttempt} de {ReconnectDelays.Length}) em {delay.TotalSeconds:0} s");
        Look = PlayerLook.Loading;
        CanStop = true;
        StatusText = $"Reconectando… (tentativa {_reconnectAttempt} de {ReconnectDelays.Length})";
        if (IsFullScreen) ShowOsd(StatusText);
        _reconnectTimer.Interval = delay;
        _reconnectTimer.Start();
    }

    private async void OnPlayerState(int request, PlayerState state, string? detail)
    {
        if (_vodRequest != 0 && request == _vodRequest)
        {
            OnVodState(request, state, detail);
            return;
        }
        // Events of a channel the user already left, or after a stop or an error, do not matter.
        if (request != _playRequest || NowPlaying is null) return;

        switch (state)
        {
            case PlayerState.Opening:
                if (_reconnectAttempt == 0) StatusText = "Conectando…";
                break;

            case PlayerState.Buffering:
                if (_reconnectAttempt > 0 && !_live) break; // keep "Reconectando…" up
                // Before the first picture, 0% means the server has not answered yet. On air it is
                // VLC refilling its buffer (a hiccup in the stream).
                StatusText = !_live && detail == "0%" ? "Conectando…" : $"Carregando {detail}";
                if (!_live) Look = PlayerLook.Loading;
                break;

            case PlayerState.Playing when detail is not null:
                // Stream open, buffer still filling: show the video area, keep the progress text.
                IsVideoVisible = true;
                if (_reconnectAttempt == 0) StatusText = "Carregando…";
                break;

            case PlayerState.Playing:
                IsVideoVisible = true;
                StatusText = "Ao vivo";
                Look = PlayerLook.Live;
                NowPlaying.IsLive = true;
                _player.Volume = Volume;
                if (!_live)
                {
                    _live = true;
                    _slowTimer.Stop();
                    _watchdog.Stop();
                    _frozenTimer.Start();
                    var id = NowPlaying.Channel.StreamId;
                    if (!_profile.Formats.TryGetValue(id, out var saved) || saved != _currentExtension)
                    {
                        _profile.Formats[id] = _currentExtension;
                        SaveProfileSoon();
                    }
                    if (_reconnectAttempt > 0)
                    {
                        Log.Info($"{NowPlaying.Name} voltou na tentativa {_reconnectAttempt}");
                        if (IsFullScreen) ShowOsd($"{NowPlaying.Name} voltou");
                        _reconnectAttempt = 0;
                    }
                    else
                    {
                        _profile.AddRecent(id, DateTimeOffset.Now);
                        Recents.Count = CountExisting(_profile.Recents.Select(r => r.Id));
                        SaveProfileSoon();
                    }
                    Log.Info($"No ar: {NowPlaying.Name} (.{_currentExtension}" +
                             $"{(_isRetryInOtherFormat ? ", depois de falhar no outro formato" : "")})");
                    _ = ApplySavedAudioAsync(request);
                    await ShowMediaInfoAsync(request);
                }
                break;

            case PlayerState.Error when _live:
                LostSignal($"erro no meio da transmissão ({detail ?? "sem detalhe"})");
                break;

            case PlayerState.Ended when _live:
                LostSignal("a transmissão caiu");
                break;

            case PlayerState.Error:
            case PlayerState.Ended:
                // Failed (or closed) before any picture.
                if (TryOtherFormat(detail ?? (state == PlayerState.Ended ? "fim imediato" : "erro"))) break;
                if (_reconnectAttempt > 0)
                {
                    LostSignal($"a tentativa falhou ({detail ?? "sem detalhe"})");
                    break;
                }
                Log.Warn($"Erro ao tocar {NowPlaying.Name} (.{_currentExtension}, causa: {detail ?? "não informada"})");
                var problem = Display.Problem(detail);
                ShowProblem(problem.Title, problem.Detail);
                break;
        }
    }

    /// <summary>The picture size is only known once the first frames are decoded, so ask a few times.</summary>
    private async Task ShowMediaInfoAsync(int request)
    {
        for (var attempt = 0; attempt < 4; attempt++)
        {
            await Task.Delay(attempt == 0 ? 700 : 1500);
            if (request != _playRequest) return;
            var info = await _player.DescribeCurrentAsync();
            if (request != _playRequest) return;
            MediaInfo = info?.Text;
            if (info is { HasSize: true } or { HasVideo: false })
            {
                Log.Info($"Formato: {info.Text}");
                return;
            }
        }
    }

    private void ShowProblem(string title, string detail)
    {
        StopPlayerTimers();
        _playRequest = 0;
        _live = false;
        if (NowPlaying is not null) NowPlaying.IsLive = false;
        CanStop = false;
        IsVideoVisible = false;
        MediaInfo = null;
        Look = PlayerLook.Problem;
        StatusText = title;
        ProblemTitle = title;
        ProblemDetail = detail;
        if (IsFullScreen) ShowOsd(title);
    }

    // ---- Audio and subtitles -------------------------------------------------------------------

    public async Task<IReadOnlyList<TrackChoice>> GetAudioChoicesAsync()
    {
        var tracks = await _player.AudioTracksAsync();
        return tracks.Select(t => new TrackChoice(t.Id, Display.TrackLabel(t.Name), t.Name, t.IsCurrent)).ToList();
    }

    public async Task<IReadOnlyList<TrackChoice>> GetSubtitleChoicesAsync()
    {
        var tracks = await _player.SubtitleTracksAsync();
        return tracks.Select(t => new TrackChoice(t.Id, t.Id < 0 ? "Desativada" : Display.TrackLabel(t.Name), t.Name, t.IsCurrent)).ToList();
    }

    public async Task SelectAudioAsync(TrackChoice choice)
    {
        await _player.SetAudioTrackAsync(choice.Id);
        var mediaId = IsVodPlaying ? VodMediaId() : NowPlaying?.Channel.StreamId ?? 0;
        if (mediaId != 0)
        {
            _profile.AudioTracks[mediaId] = choice.RawName;
            SaveProfileSoon();
        }
        Log.Info($"Áudio escolhido: {choice.Label}");
        ShowOsd($"Áudio: {choice.Label}");
    }

    public async Task SelectSubtitleAsync(TrackChoice choice)
    {
        await _player.SetSubtitleAsync(choice.Id);
        Log.Info($"Legenda escolhida: {choice.Label}");
        ShowOsd($"Legenda: {choice.Label}");
    }

    /// <summary>Puts back the audio track the user picked for this channel last time.</summary>
    private async Task ApplySavedAudioAsync(int request)
    {
        if (NowPlaying is not { } item || !_profile.AudioTracks.TryGetValue(item.Channel.StreamId, out var wanted)) return;
        await Task.Delay(1200); // the track list fills in as the stream is read
        if (request != _playRequest) return;

        var tracks = await _player.AudioTracksAsync();
        var match = tracks.FirstOrDefault(t => t.Name == wanted);
        if (match.Name is null || match.IsCurrent || request != _playRequest) return;
        await _player.SetAudioTrackAsync(match.Id);
        Log.Info($"Áudio lembrado para {item.Name}: {Display.TrackLabel(wanted)}");
    }
}
