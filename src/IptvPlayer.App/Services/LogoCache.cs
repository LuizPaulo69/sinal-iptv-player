using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using IptvPlayer.Core;

namespace IptvPlayer.App.Services;

/// <summary>
/// Channel logos (and, in a second instance, movie and series posters). Downloaded at most 6 at a time,
/// kept on disk (%LOCALAPPDATA%\IptvPlayer\logos or \capas) and in memory (the most recently used).
/// Pictures are decoded small and off the UI thread, so scrolling a long list never waits for them.
/// A picture that fails is not asked again for 3 days.
/// </summary>
public sealed class LogoCache
{
    private const int MaxDownloadBytes = 4 * 1024 * 1024;
    private static readonly TimeSpan RetryFailedAfter = TimeSpan.FromDays(3);

    private readonly int MaxInMemory;
    private readonly int DecodeHeight;
    private readonly long _maxDiskBytes;
    private readonly HttpClient _http;
    private readonly string _dir;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, LinkedListNode<(string Url, ImageSource Image)>> _memory = [];
    private readonly LinkedList<(string Url, ImageSource Image)> _recent = new();
    private readonly ConcurrentDictionary<string, Task<ImageSource?>> _inflight = new();
    private readonly ConcurrentDictionary<string, byte> _failed = new();
    private readonly SemaphoreSlim _downloads = new(6);
    private int _loaded, _failures, _loggedFailures;

    /// <param name="decodeHeight">Pixels high the pictures are decoded to (logos are small, posters are not).</param>
    public LogoCache(string dir, int decodeHeight = 64, int maxInMemory = 800, int maxDiskMegabytes = 150)
    {
        _dir = dir;
        DecodeHeight = decodeHeight;
        MaxInMemory = maxInMemory;
        _maxDiskBytes = maxDiskMegabytes * 1024L * 1024L;
        Directory.CreateDirectory(dir);
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            ConnectTimeout = TimeSpan.FromSeconds(6),
            MaxConnectionsPerServer = 4,
        };
        _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) IptvPlayer");
        _ = Task.Run(TrimDisk);
    }

    /// <summary>The app-wide instance for channel logos; set at startup.</summary>
    public static LogoCache? Current { get; set; }

    /// <summary>The app-wide instance for movie and series posters and backdrops; set at startup.</summary>
    public static LogoCache? Posters { get; set; }

    public int Loaded => Volatile.Read(ref _loaded);
    public int Failures => Volatile.Read(ref _failures);

    /// <summary>The picture, if it is already in memory.</summary>
    public ImageSource? TryGet(string url)
    {
        lock (_gate)
        {
            if (!_memory.TryGetValue(url, out var node)) return null;
            _recent.Remove(node);
            _recent.AddFirst(node);
            return node.Value.Image;
        }
    }

    /// <summary>Loads from disk or the web. Never throws: a logo that cannot be had is null.</summary>
    public Task<ImageSource?> GetAsync(string url)
    {
        if (TryGet(url) is { } ready) return Task.FromResult<ImageSource?>(ready);
        if (_failed.ContainsKey(url) || !IsWebUrl(url)) return Task.FromResult<ImageSource?>(null);
        return _inflight.GetOrAdd(url, u => Task.Run(() => LoadAsync(u)));
    }

    private async Task<ImageSource?> LoadAsync(string url)
    {
        var file = Path.Combine(_dir, Key(url) + ".img");
        var failMark = Path.Combine(_dir, Key(url) + ".falha");
        try
        {
            byte[]? bytes = null;
            if (File.Exists(file))
            {
                bytes = await File.ReadAllBytesAsync(file);
            }
            else if (File.Exists(failMark) && DateTime.UtcNow - File.GetLastWriteTimeUtc(failMark) < RetryFailedAfter)
            {
                return Fail(url, null, null);
            }
            else
            {
                bytes = await DownloadAsync(url);
                if (bytes is null) return Fail(url, failMark, "download");
                await WriteAtomicAsync(file, bytes);
            }

            var image = Decode(bytes);
            if (image is null)
            {
                TryDelete(file);
                return Fail(url, failMark, "formato");
            }

            Remember(url, image);
            Interlocked.Increment(ref _loaded);
            return image;
        }
        catch (Exception e)
        {
            return Fail(url, failMark, e.GetType().Name);
        }
        finally
        {
            _inflight.TryRemove(url, out _);
        }
    }

    private async Task<byte[]?> DownloadAsync(string url)
    {
        await _downloads.WaitAsync();
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cts.Token);
            if (!response.IsSuccessStatusCode) return null;
            if (response.Content.Headers.ContentLength > MaxDownloadBytes) return null;
            var bytes = await response.Content.ReadAsByteArrayAsync(cts.Token);
            return bytes.Length is > 0 and <= MaxDownloadBytes ? bytes : null;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException)
        {
            return null;
        }
        finally
        {
            _downloads.Release();
        }
    }

    private ImageSource? Decode(byte[] bytes)
    {
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            image.DecodePixelHeight = DecodeHeight;
            image.StreamSource = new MemoryStream(bytes);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception)
        {
            return null; // SVG, broken file, HTML error page saved as .png, ...
        }
    }

    private void Remember(string url, ImageSource image)
    {
        lock (_gate)
        {
            if (_memory.ContainsKey(url)) return;
            _memory[url] = _recent.AddFirst((url, image));
            while (_recent.Count > MaxInMemory)
            {
                var last = _recent.Last!;
                _recent.RemoveLast();
                _memory.Remove(last.Value.Url);
            }
        }
    }

    private ImageSource? Fail(string url, string? failMark, string? reason)
    {
        _failed.TryAdd(url, 0);
        Interlocked.Increment(ref _failures);
        if (failMark is not null)
        {
            try { File.WriteAllText(failMark, reason ?? ""); }
            catch (IOException) { }
        }
        if (reason is not null && Interlocked.Increment(ref _loggedFailures) <= 20)
            Log.Info($"Logo não carregou ({reason}): {url}");
        return null;
    }

    private static async Task WriteAtomicAsync(string file, byte[] bytes)
    {
        var tmp = file + "." + Environment.CurrentManagedThreadId + ".tmp";
        await File.WriteAllBytesAsync(tmp, bytes);
        File.Move(tmp, file, overwrite: true);
    }

    private static void TryDelete(string file)
    {
        try { File.Delete(file); }
        catch (IOException) { }
    }

    /// <summary>Bytes the pictures take on disk. Slow on big folders: call it off the UI thread.</summary>
    public long DiskBytes()
    {
        try
        {
            return new DirectoryInfo(_dir).EnumerateFiles("*.img").Sum(f => f.Length);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    /// <summary>
    /// Deletes the pictures saved on disk and forgets which ones failed, so those are tried again. The ones in
    /// memory stay, so nothing on screen goes blank. Returns the bytes freed. Call it off the UI thread.
    /// </summary>
    public long ClearDisk()
    {
        long freed = 0;
        try
        {
            foreach (var file in new DirectoryInfo(_dir).EnumerateFiles())
            {
                if (file.Extension is not (".img" or ".falha" or ".tmp")) continue;
                try
                {
                    var length = file.Extension == ".img" ? file.Length : 0;
                    file.Delete();
                    freed += length;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    // In use by a download right now: it goes next time.
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Warn("Não consegui limpar a pasta de imagens", e);
        }
        _failed.Clear();
        Log.Info($"Imagens apagadas de {_dir}: {freed / 1048576.0:0.0} MB");
        return freed;
    }

    /// <summary>Keeps the disk cache under its limit by dropping the least recently written files.</summary>
    private void TrimDisk()
    {
        try
        {
            var files = new DirectoryInfo(_dir).GetFiles("*.img");
            long total = files.Sum(f => f.Length);
            var limit = _maxDiskBytes;
            if (total <= limit) return;
            foreach (var f in files.OrderBy(f => f.LastWriteTimeUtc))
            {
                if (total <= limit * 8 / 10) break;
                total -= f.Length;
                f.Delete();
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Warn("Não consegui limpar o cache de logos", e);
        }
    }

    private static bool IsWebUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps);

    private static string Key(string url) =>
        Convert.ToHexStringLower(SHA1.HashData(Encoding.UTF8.GetBytes(url)));
}
