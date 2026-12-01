using System.Globalization;
using System.IO.Compression;
using System.Net;
using IptvPlayer.Core.Xtream;

namespace IptvPlayer.Core.Epg;

/// <summary>
/// One account's guide files, in contas\&lt;key&gt;\guia. Each download gets a new file name, so a guide
/// still on screen keeps reading descriptions from its own file while a newer one is written.
/// </summary>
public sealed class GuideStore(string directory)
{
    public string Directory { get; } = directory;

    public string NewFilePath(DateTimeOffset fetchedAt) =>
        Path.Combine(Directory, "guia-" + fetchedAt.UtcTicks.ToString("D19", CultureInfo.InvariantCulture) + ".bin");

    /// <summary>The most recent guide that can be read, or null.</summary>
    public TvGuide? LoadNewest()
    {
        if (!System.IO.Directory.Exists(Directory)) return null;
        foreach (var file in System.IO.Directory.GetFiles(Directory, "guia-*.bin").OrderByDescending(f => f, StringComparer.Ordinal))
        {
            try
            {
                return TvGuide.Load(file);
            }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                Log.Warn($"Não consegui ler o guia salvo {Path.GetFileName(file)}", e);
            }
        }
        return null;
    }

    /// <summary>Removes older guides and leftovers of interrupted downloads. Files still in use are left for next time.</summary>
    public void DeleteAllExcept(string keep)
    {
        if (!System.IO.Directory.Exists(Directory)) return;
        var keepFull = Path.GetFullPath(keep);
        foreach (var file in System.IO.Directory.GetFiles(Directory))
        {
            if (string.Equals(Path.GetFullPath(file), keepFull, StringComparison.OrdinalIgnoreCase)) continue;
            var name = Path.GetFileName(file);
            if (!name.StartsWith("guia-", StringComparison.Ordinal) && !name.EndsWith(".tmp", StringComparison.Ordinal)) continue;
            try { File.Delete(file); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}

/// <summary>Where a guide download is: bytes arriving, then programmes being sorted into the guide.</summary>
public sealed record GuideProgress(bool Building, long Bytes, int Programmes);

/// <summary>Downloads the panel's XMLTV guide (xmltv.php) and turns it into a <see cref="TvGuide"/>.</summary>
public static class GuideDownloader
{
    public static readonly TimeSpan KeepPast = TimeSpan.FromHours(6);
    public static readonly TimeSpan KeepAhead = TimeSpan.FromDays(3);

    /// <summary>Some panels take a long time to start answering while they assemble a big guide.</summary>
    public static TimeSpan HeadersTimeout { get; set; } = TimeSpan.FromMinutes(2);

    /// <summary>How long the download may go without receiving anything.</summary>
    public static TimeSpan StallTimeout { get; set; } = TimeSpan.FromSeconds(45);

    private const long MaxBytes = 2L << 30;

    public static string XmltvUrl(XtreamAccount account) =>
        $"{account.Server}/xmltv.php?username={Uri.EscapeDataString(account.Username)}&password={Uri.EscapeDataString(account.Password)}";

    /// <param name="http">A client without its own timeout: this method applies its own limits.</param>
    public static async Task<TvGuide> DownloadAsync(HttpClient http, XtreamAccount account, IEnumerable<LiveChannel> channels,
        GuideStore store, DateTimeOffset now, IProgress<GuideProgress>? progress = null, CancellationToken ct = default)
    {
        System.IO.Directory.CreateDirectory(store.Directory);
        var xml = Path.Combine(store.Directory, "baixando-xmltv.tmp");
        try
        {
            await DownloadFileAsync(http, XmltvUrl(account), xml, progress, ct);
            return Build(xml, channels, store, now, progress, ct);
        }
        finally
        {
            try { File.Delete(xml); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>Builds and saves the guide from an XMLTV file (plain or gzip).</summary>
    public static TvGuide Build(string xmltvPath, IEnumerable<LiveChannel> channels, GuideStore store, DateTimeOffset now,
        IProgress<GuideProgress>? progress = null, CancellationToken ct = default)
    {
        using var builder = new GuideBuilder(store.Directory, channels, now, KeepPast, KeepAhead);
        XmltvReadResult result;
        using (var stream = OpenMaybeGzip(xmltvPath))
        {
            var reported = 0;
            result = XmltvReader.Read(stream, builder.AddChannel, p =>
            {
                builder.AddProgramme(p);
                if (builder.Read - reported < 25_000) return;
                reported = builder.Read;
                progress?.Report(new GuideProgress(true, 0, builder.Read));
            }, ct);
        }

        if (result.Programmes == 0)
        {
            // An empty answer, an error page or JSON instead of XMLTV all end up here.
            if (result.Channels == 0) throw new EpgException("O provedor não mandou o guia de programação.");
            throw new EpgException(result.CutShort
                ? "O guia de programação do provedor veio com defeito."
                : "O guia de programação do provedor veio sem nenhum programa.");
        }
        if (builder.Kept == 0)
            throw new EpgException("O guia do provedor não tem programação para os canais desta lista.");
        if (result.CutShort)
            Log.Warn($"Guia de programação cortado no meio ({result.Problem}); usando os {result.Programmes} programas lidos");

        ct.ThrowIfCancellationRequested();
        var path = store.NewFilePath(now);
        builder.Save(path, now);
        var guide = TvGuide.Load(path);
        store.DeleteAllExcept(path);
        return guide;
    }

    internal static Stream OpenMaybeGzip(string path)
    {
        var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan);
        Span<byte> head = stackalloc byte[2];
        var n = file.Read(head);
        file.Position = 0;
        return n == 2 && head[0] == 0x1F && head[1] == 0x8B
            ? new BufferedStream(new GZipStream(file, CompressionMode.Decompress), 1 << 16)
            : file;
    }

    private static async Task DownloadFileAsync(HttpClient http, string url, string destination,
        IProgress<GuideProgress>? progress, CancellationToken ct)
    {
        HttpResponseMessage response;
        using (var headers = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            headers.CancelAfter(HeadersTimeout);
            try
            {
                response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, headers.Token);
            }
            catch (OperationCanceledException e) when (!ct.IsCancellationRequested)
            {
                throw new EpgException("O provedor demorou demais para começar a mandar o guia de programação.", e);
            }
            catch (HttpRequestException e)
            {
                throw new EpgException("Não consegui baixar o guia de programação. Confira a internet.", e);
            }
        }

        using (response)
        {
            switch (response.StatusCode)
            {
                case HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden:
                    throw new EpgException("O provedor não liberou o guia de programação para esta conta.");
                case HttpStatusCode.NotFound:
                    throw new EpgException("Este provedor não tem guia de programação.");
            }
            if (!response.IsSuccessStatusCode)
                throw new EpgException($"O servidor do provedor deu erro {(int)response.StatusCode} ao mandar o guia.");

            await using var body = await response.Content.ReadAsStreamAsync(ct);
            await using var file = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true);
            using var stall = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var buffer = new byte[1 << 16];
            long total = 0, reported = 0;
            while (true)
            {
                stall.CancelAfter(StallTimeout);
                int read;
                try
                {
                    read = await body.ReadAsync(buffer, stall.Token);
                }
                catch (OperationCanceledException e) when (!ct.IsCancellationRequested)
                {
                    throw new EpgException("O guia de programação parou de chegar no meio do download.", e);
                }
                catch (Exception e) when (e is HttpRequestException or IOException)
                {
                    throw new EpgException("A conexão caiu enquanto o guia de programação chegava.", e);
                }
                if (read == 0) break;

                await file.WriteAsync(buffer.AsMemory(0, read), ct);
                total += read;
                if (total > MaxBytes) throw new EpgException("O guia de programação do provedor é grande demais.");
                if (total - reported >= 1 << 20)
                {
                    reported = total;
                    progress?.Report(new GuideProgress(false, total, 0));
                }
            }
            progress?.Report(new GuideProgress(false, total, 0));
        }
    }
}
