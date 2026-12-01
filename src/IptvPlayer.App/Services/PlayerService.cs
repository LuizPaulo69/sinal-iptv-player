using System.Windows.Threading;
using IptvPlayer.Core;
using IptvPlayer.Core.Settings;
using LibVLCSharp.Shared;

namespace IptvPlayer.App.Services;

public sealed record MediaDescription(string Text, bool HasVideo, bool HasSize);

public enum PlayerState
{
    Opening,
    Buffering,
    Playing,
    Paused,
    Error,
    Ended,
}

/// <summary>
/// Wraps the VLC engine. LibVLC calls can block for seconds when a stream does not answer, and
/// LibVLC raises its events on its own threads, so every command runs on a background queue and
/// every event is handed back to the UI thread. That is what keeps the window responsive while a
/// channel is stuck.
/// </summary>
public sealed class PlayerService
{
    private const int MaxVlcLogLinesPerChannel = 40;

    private readonly Dispatcher _ui;
    private readonly AppSettings _settings;
    private readonly LibVLC _libVlc;
    private readonly SemaphoreSlim _queue = new(1, 1);
    private int _request;          // bumped by every Play/Stop; a queued command that is no longer the latest is skipped
    private int _loadedRequest;    // the Play request whose stream is in VLC now; every event is tagged with it
    private int _vlcLogLines;
    private volatile bool _started;   // VLC opened the current stream
    private volatile bool _cacheFull; // and filled its buffer, so pictures are flowing
    private int _lastCachePercent = -1;
    private volatile int _httpError;      // last HTTP error VLC logged for the stream being opened
    private volatile bool _connectFailed; // VLC logged that the stream's server could not be reached
    private long _lastProgressTick;       // when VLC last reported the playback time moving forward
    private long _timeMs;                 // playback position of the current stream (movies and episodes)
    private long _lengthMs;               // and its length, once VLC knows it
    private bool _disposed;

    /// <summary>
    /// Raised on the UI thread with the id <see cref="Play"/> returned for that stream, so a late event
    /// from the previous channel is never taken for the new one. Detail: buffering percent for
    /// <see cref="PlayerState.Buffering"/>; for <see cref="PlayerState.Playing"/> it is "carregando"
    /// while the stream is open but the buffer is still filling (VLC reports Playing before the first
    /// picture), and null once live. For <see cref="PlayerState.Error"/> and <see cref="PlayerState.Ended"/>
    /// it is the cause VLC logged: an HTTP status such as "404", <see cref="VlcLog.NoConnection"/>, or null.
    /// </summary>
    public event Action<int, PlayerState, string?>? StateChanged;

    public MediaPlayer MediaPlayer { get; }

    /// <summary>
    /// Raised on the UI thread during shutdown, after playback stopped and before VLC is freed:
    /// video views must let go of the player now.
    /// </summary>
    public event Action? Detaching;

    public bool IsShutDown => _disposed;

    /// <param name="settings">Read at every <see cref="Play"/> (buffer, decoding, languages); the sound output only here.</param>
    public PlayerService(Dispatcher ui, AppSettings settings)
    {
        _ui = ui;
        _settings = settings;
        string[] options = ["--no-video-title-show", "--no-snapshot-preview"];
        // VLC's default Windows audio output (WASAPI) takes 650-850 ms to close when switching
        // channels; DirectSound closes in about 100 ms, so zapping is that much faster.
        if (settings.AudioOutput == AppSettings.DirectSound) options = [.. options, "--aout=directsound"];
        // Diagnostics only: extra VLC switches, e.g. IPTVPLAYER_VLC_ARGS="--aout=directsound".
        var extra = Environment.GetEnvironmentVariable("IPTVPLAYER_VLC_ARGS");
        if (!string.IsNullOrWhiteSpace(extra)) options = [.. options, .. extra.Split(' ', StringSplitOptions.RemoveEmptyEntries)];
        _libVlc = new LibVLC(options);
        _libVlc.Log += OnVlcLog;

        MediaPlayer = new MediaPlayer(_libVlc)
        {
            // Mouse and keyboard stay with the app window, not with VLC's video surface.
            EnableKeyInput = false,
            EnableMouseInput = false,
        };
        MediaPlayer.Opening += (_, _) => Raise(PlayerState.Opening, null);
        MediaPlayer.Buffering += OnBuffering;
        MediaPlayer.Playing += (_, _) =>
        {
            _started = true;
            Raise(PlayerState.Playing, _cacheFull ? null : "carregando");
        };
        MediaPlayer.EncounteredError += (_, _) => Raise(PlayerState.Error, FailureCause());
        MediaPlayer.EndReached += (_, _) => Raise(PlayerState.Ended, FailureCause());
        MediaPlayer.Paused += (_, _) => Raise(PlayerState.Paused, null);
        MediaPlayer.TimeChanged += (_, e) =>
        {
            Volatile.Write(ref _lastProgressTick, Environment.TickCount64);
            Interlocked.Exchange(ref _timeMs, e.Time);
        };
        MediaPlayer.LengthChanged += (_, e) => Interlocked.Exchange(ref _lengthMs, e.Length);

        Log.Info($"VLC {_libVlc.Version} pronto (som: {(settings.AudioOutput == AppSettings.DirectSound ? "DirectSound" : "padrão do Windows")})");
    }

    /// <summary>The VLC options of the last stream opened (self-test).</summary>
    public IReadOnlyList<string> LastMediaOptions { get; private set; } = [];

    public int Volume
    {
        get => MediaPlayer.Volume;
        set => MediaPlayer.Volume = Math.Clamp(value, 0, 100);
    }

    public bool Mute
    {
        get => MediaPlayer.Mute;
        set => MediaPlayer.Mute = value;
    }

    public bool HasVideoSurface => MediaPlayer.Hwnd != IntPtr.Zero;

    /// <summary>How many times <see cref="Play"/> was called. The self-test uses it to catch double opens.</summary>
    public int PlayCount => Volatile.Read(ref _playCount);
    private int _playCount;

    /// <summary>
    /// How long since the playback clock last moved. While a live channel plays it moves several times a
    /// second; a channel whose server stopped sending (without closing the connection) stops moving it.
    /// </summary>
    public long MillisecondsSinceProgress => Environment.TickCount64 - Volatile.Read(ref _lastProgressTick);

    /// <summary>Where the movie or episode playing is, in milliseconds (0 for live channels that do not say).</summary>
    public long TimeMs => Interlocked.Read(ref _timeMs);

    /// <summary>How long the movie or episode is, in milliseconds (0 until VLC knows).</summary>
    public long LengthMs => Interlocked.Read(ref _lengthMs);

    /// <summary>Queues the stream and returns at once with the id its events will carry.</summary>
    /// <param name="startSeconds">For movies and episodes: where to start (resuming).</param>
    public int Play(string url, double? startSeconds = null)
    {
        Interlocked.Increment(ref _playCount);
        var request = Interlocked.Increment(ref _request);
        // Read here, on the UI thread, where the settings change: what the user chose when asking.
        var options = new List<string>(_settings.MediaOptions()) { ":http-reconnect" };
        if (startSeconds is > 0)
            options.Add(":start-time=" + startSeconds.Value.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture));
        LastMediaOptions = options;
        _ = RunAsync(request, () =>
        {
            if (!HasVideoSurface) Log.Warn("A área de vídeo ainda não estava pronta ao abrir o canal");

            // Stop first, so whatever the old stream says while closing still carries the old id.
            var clock = System.Diagnostics.Stopwatch.StartNew();
            MediaPlayer.Stop();
            var stopMs = clock.ElapsedMilliseconds;
            Volatile.Write(ref _loadedRequest, request);
            _started = false;
            _cacheFull = false;
            _lastCachePercent = -1;
            _httpError = 0;
            _connectFailed = false;
            Volatile.Write(ref _lastProgressTick, Environment.TickCount64);
            Interlocked.Exchange(ref _vlcLogLines, 0);
            Interlocked.Exchange(ref _timeMs, startSeconds is > 0 ? (long)(startSeconds.Value * 1000) : 0);
            Interlocked.Exchange(ref _lengthMs, 0);
            Log.Info($"Abrindo {url}{(startSeconds is > 0 ? $" a partir de {startSeconds:0} s" : "")} (o anterior levou {stopMs} ms para fechar) · {string.Join(' ', options)}");

            using var media = new Media(_libVlc, url, FromType.FromLocation, [.. options]);
            if (!MediaPlayer.Play(media)) Raise(PlayerState.Error, null);
        });
        return request;
    }

    /// <summary>Pauses or resumes the movie or episode playing. Does not cancel a queued stream.</summary>
    public Task SetPauseAsync(bool pause) => RunNowAsync(() => MediaPlayer.SetPause(pause));

    /// <summary>Jumps to a position of the movie or episode playing.</summary>
    public Task SeekAsync(long ms) => RunNowAsync(() =>
    {
        if (!MediaPlayer.IsSeekable) return;
        MediaPlayer.Time = Math.Max(0, ms);
        Interlocked.Exchange(ref _timeMs, Math.Max(0, ms));
    });

    public Task StopAsync()
    {
        var request = Interlocked.Increment(ref _request);
        return RunAsync(request, () =>
        {
            MediaPlayer.Stop();
            Volatile.Write(ref _loadedRequest, 0);
        });
    }

    /// <summary>Codec and size of what is playing, e.g. "H.265 (HEVC) · 1920×1080 · Áudio AC3 (Dolby)".</summary>
    public Task<MediaDescription?> DescribeCurrentAsync() => Task.Run(() =>
    {
        try
        {
            using var media = MediaPlayer.Media;
            if (media is null) return null;

            string? video = null, audio = null;
            foreach (var track in media.Tracks)
            {
                if (track.TrackType == TrackType.Video && video is null) video = Display.CodecName(track.Codec);
                else if (track.TrackType == TrackType.Audio && audio is null) audio = Display.CodecName(track.Codec);
            }

            uint width = 0, height = 0;
            MediaPlayer.Size(0, ref width, ref height);

            var parts = new List<string>();
            if (video is not null) parts.Add(video);
            if (width > 0 && height > 0) parts.Add($"{width}×{height}");
            if (audio is not null) parts.Add("Áudio " + audio);
            if (video is null && audio is not null) parts.Insert(0, "Só áudio");
            return parts.Count == 0
                ? null
                : new MediaDescription(string.Join(" · ", parts), video is not null, width > 0 && height > 0);
        }
        catch (Exception e)
        {
            Log.Warn("Não consegui ler o formato do canal", e);
            return null;
        }
    });

    /// <summary>Decoder counters of the current stream, to prove picture and sound really flow.</summary>
    public Task<string?> StatisticsAsync() => Task.Run(() =>
    {
        using var media = MediaPlayer.Media;
        if (media is null) return null;
        var s = media.Statistics;
        return $"vídeo {s.DecodedVideo} decodificados/{s.DisplayedPictures} mostrados/{s.LostPictures} perdidos · " +
               $"áudio {s.DecodedAudio} decodificados/{s.PlayedAudioBuffers} tocados/{s.LostAudioBuffers} perdidos · " +
               $"volume {MediaPlayer.Volume}{(MediaPlayer.Mute ? " (mudo)" : "")}";
    });

    /// <summary>The audio tracks of what is playing (VLC's "Disable" entry left out).</summary>
    public Task<IReadOnlyList<(int Id, string Name, bool IsCurrent)>> AudioTracksAsync() => Task.Run(() =>
    {
        var current = MediaPlayer.AudioTrack;
        IReadOnlyList<(int, string, bool)> list = MediaPlayer.AudioTrackDescription
            .Where(t => t.Id >= 0)
            .Select(t => (t.Id, t.Name ?? "", t.Id == current))
            .ToList();
        return list;
    });

    /// <summary>The subtitle tracks, starting with VLC's "Disable" (id -1).</summary>
    public Task<IReadOnlyList<(int Id, string Name, bool IsCurrent)>> SubtitleTracksAsync() => Task.Run(() =>
    {
        var current = MediaPlayer.Spu;
        IReadOnlyList<(int, string, bool)> list = MediaPlayer.SpuDescription
            .Select(t => (t.Id, t.Name ?? "", t.Id == current))
            .ToList();
        return list;
    });

    public Task<bool> SetAudioTrackAsync(int id) => Task.Run(() => MediaPlayer.SetAudioTrack(id));

    public Task<bool> SetSubtitleAsync(int id) => Task.Run(() => MediaPlayer.SetSpu(id));

    /// <summary>Saves the current video frame as PNG. Used by the self-test.</summary>
    public Task<bool> SnapshotAsync(string path) => Task.Run(() => MediaPlayer.TakeSnapshot(0, path, 0, 0));

    /// <summary>Stops playback and frees VLC. Gives up after a few seconds so closing never hangs.</summary>
    public async Task ShutdownAsync()
    {
        if (_disposed) return;

        var stop = StopAsync();
        if (await Task.WhenAny(stop, Task.Delay(TimeSpan.FromSeconds(3))) != stop)
            Log.Warn("O VLC demorou para parar ao fechar");
        Detaching?.Invoke();

        _disposed = true;
        Interlocked.Increment(ref _request);

        var work = Task.Run(async () =>
        {
            await _queue.WaitAsync().ConfigureAwait(false);
            try
            {
                MediaPlayer.Stop();
                MediaPlayer.Dispose();
                _libVlc.Log -= OnVlcLog;
                _libVlc.Dispose();
            }
            finally
            {
                _queue.Release();
            }
        });

        if (await Task.WhenAny(work, Task.Delay(TimeSpan.FromSeconds(4))) != work)
            Log.Warn("O VLC demorou para fechar; saindo assim mesmo");
    }

    private async Task RunAsync(int request, Action action)
    {
        await _queue.WaitAsync().ConfigureAwait(false);
        try
        {
            // While the user zaps through channels, only the last click matters.
            if (request != Volatile.Read(ref _request) || _disposed) return;
            await Task.Run(action).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            Log.Error("Falha no player", e);
            Raise(PlayerState.Error, null);
        }
        finally
        {
            _queue.Release();
        }
    }

    /// <summary>Runs on the player queue without replacing what is queued (pause, seek).</summary>
    private async Task RunNowAsync(Action action)
    {
        await _queue.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed) return;
            await Task.Run(action).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            Log.Warn("Falha no player", e);
        }
        finally
        {
            _queue.Release();
        }
    }

    private void OnBuffering(object? sender, MediaPlayerBufferingEventArgs e)
    {
        var percent = (int)Math.Clamp(e.Cache, 0, 100);
        // Coalesce: VLC sends dozens of these per second.
        if (percent == _lastCachePercent || (percent < 100 && Math.Abs(percent - _lastCachePercent) < 5 && _lastCachePercent >= 0))
            return;
        _lastCachePercent = percent;

        if (percent >= 100)
        {
            _cacheFull = true;
            if (_started) Raise(PlayerState.Playing, null);
        }
        else
        {
            Raise(PlayerState.Buffering, $"{percent}%");
        }
    }

    private void OnVlcLog(object? sender, LogEventArgs e)
    {
        if (e.Level < LogLevel.Error) return;

        // VLC's error event carries no reason; its log lines do. They arrive before the event,
        // on the same thread, so the event handler can read what was found here.
        if (VlcLog.HttpError(e.Message) is { } status) _httpError = status;
        else if (VlcLog.IsConnectionFailure(e.Message)) _connectFailed = true;

        if (Interlocked.Increment(ref _vlcLogLines) > MaxVlcLogLinesPerChannel) return;
        Log.Warn($"vlc {e.Module}: {e.Message}");
    }

    /// <summary>"404"-style HTTP status, <see cref="VlcLog.NoConnection"/>, or null if VLC said nothing useful.</summary>
    private string? FailureCause() =>
        _httpError > 0 ? _httpError.ToString(System.Globalization.CultureInfo.InvariantCulture)
        : _connectFailed ? VlcLog.NoConnection
        : null;

    private void Raise(PlayerState state, string? detail)
    {
        var request = Volatile.Read(ref _loadedRequest);
        _ui.BeginInvoke(() => StateChanged?.Invoke(request, state, detail));
    }
}
