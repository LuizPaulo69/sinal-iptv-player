using System.Net;
using System.Text.Json;

namespace IptvPlayer.Core.Xtream;

/// <summary>
/// Talks to an Xtream Codes panel (player_api.php). One instance per logged-in account.
/// Lists are fetched one category at a time, so a huge catalog never has to be loaded at once.
/// </summary>
public sealed class XtreamClient(HttpClient http, XtreamAccount account)
{
    public XtreamAccount Account { get; } = account;

    public async Task<AccountInfo> LoginAsync(CancellationToken ct = default)
    {
        using var doc = await GetJsonAsync(ApiUrl(null), null, ct)
            ?? throw new XtreamException(XtreamErrorKind.InvalidCredentials,
                "O servidor não aceitou o login. Confira o usuário e a senha.");

        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("user_info", out var ui)
            || ui.ValueKind != JsonValueKind.Object)
        {
            throw new XtreamException(XtreamErrorKind.NotXtream,
                "O servidor respondeu, mas não como um Xtream Codes. Confira o endereço e a porta.");
        }

        if (JsonRead.Long(ui, "auth") != 1)
            throw new XtreamException(XtreamErrorKind.InvalidCredentials, "Usuário ou senha incorretos.");

        DateTimeOffset? expires = null;
        if (JsonRead.Long(ui, "exp_date") is { } exp and > 0)
        {
            try { expires = DateTimeOffset.FromUnixTimeSeconds(exp); }
            catch (ArgumentOutOfRangeException) { expires = null; }
        }

        return new AccountInfo(
            Status: JsonRead.Text(ui, "status") ?? "Active",
            ExpiresAt: expires,
            IsTrial: JsonRead.Long(ui, "is_trial") == 1,
            MaxConnections: JsonRead.Int(ui, "max_connections"),
            ActiveConnections: JsonRead.Int(ui, "active_cons"),
            AllowedOutputFormats: JsonRead.StrArray(ui, "allowed_output_formats"),
            ServerUtcOffset: root.TryGetProperty("server_info", out var si) ? ServerOffset(si) : null);
    }

    /// <summary>
    /// The panel sends its clock twice: "time_now" in its own zone and "timestamp_now" in UTC.
    /// The difference, rounded to 15 minutes, is its UTC offset.
    /// </summary>
    internal static TimeSpan? ServerOffset(JsonElement serverInfo)
    {
        var ts = JsonRead.Long(serverInfo, "timestamp_now");
        if (ts is null or <= 0) return null;
        if (JsonRead.Text(serverInfo, "time_now") is not { } text
            || !DateTime.TryParseExact(text, "yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var local))
        {
            return null;
        }
        DateTime utc;
        try { utc = DateTimeOffset.FromUnixTimeSeconds(ts.Value).UtcDateTime; }
        catch (ArgumentOutOfRangeException) { return null; }

        var minutes = Math.Round((local - utc).TotalMinutes / 15) * 15;
        return Math.Abs(minutes) <= 14 * 60 ? TimeSpan.FromMinutes(minutes) : null;
    }

    /// <summary>
    /// The panel's own guide for one channel (get_simple_data_table, or get_short_epg when that comes
    /// back empty). Used when the XMLTV guide does not have the channel. Empty when the panel has nothing.
    /// </summary>
    public async Task<IReadOnlyList<Epg.Programme>> GetChannelGuideAsync(long streamId, TimeSpan? serverOffset,
        CancellationToken ct = default)
    {
        var id = streamId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        using (var full = await GetJsonAsync(ApiUrl("get_simple_data_table") + "&stream_id=" + id, null, ct))
        {
            var list = EpgListings.Parse(full, serverOffset);
            if (list.Count > 0) return list;
        }
        using var brief = await GetJsonAsync(ApiUrl("get_short_epg") + "&stream_id=" + id + "&limit=20", null, ct);
        return EpgListings.Parse(brief, serverOffset);
    }

    public async Task<IReadOnlyList<LiveCategory>> GetLiveCategoriesAsync(CancellationToken ct = default)
    {
        using var doc = await GetJsonAsync(ApiUrl("get_live_categories"), null, ct);
        var list = new List<LiveCategory>();
        if (doc is null || doc.RootElement.ValueKind != JsonValueKind.Array) return list;

        foreach (var item in doc.RootElement.EnumerateArray())
        {
            var id = JsonRead.Text(item, "category_id");
            if (id is null) continue;
            list.Add(new LiveCategory(id, JsonRead.Text(item, "category_name") ?? "Sem nome"));
        }
        return list;
    }

    public async Task<IReadOnlyList<LiveChannel>> GetLiveStreamsAsync(string categoryId, CancellationToken ct = default)
    {
        var url = ApiUrl("get_live_streams") + "&category_id=" + Uri.EscapeDataString(categoryId);
        using var doc = await GetJsonAsync(url, null, ct);
        return ParseStreams(doc, categoryId);
    }

    /// <summary>
    /// Every live channel of the account in one request. Big accounts send several megabytes here;
    /// <paramref name="bytesReceived"/> reports the download as it goes.
    /// </summary>
    public async Task<IReadOnlyList<LiveChannel>> GetAllLiveStreamsAsync(
        IProgress<long>? bytesReceived = null, CancellationToken ct = default)
    {
        using var doc = await GetJsonAsync(ApiUrl("get_live_streams"), bytesReceived, ct);
        return ParseStreams(doc, null);
    }

    /// <param name="onlyCategory">When set, keeps only channels of that category (some panels ignore the filter).</param>
    private static List<LiveChannel> ParseStreams(JsonDocument? doc, string? onlyCategory)
    {
        var list = new List<LiveChannel>();
        if (doc is null || doc.RootElement.ValueKind != JsonValueKind.Array) return list;

        foreach (var item in doc.RootElement.EnumerateArray())
        {
            if (JsonRead.Long(item, "stream_id") is not { } id) continue;

            var cat = JsonRead.Text(item, "category_id");
            var cats = JsonRead.StrArray(item, "category_ids");
            if (onlyCategory is not null)
            {
                var belongs = cat == onlyCategory || cats.Contains(onlyCategory) || (cat is null && cats.Count == 0);
                if (!belongs) continue;
            }

            var primary = cat ?? onlyCategory ?? (cats.Count > 0 ? cats[0] : "");
            list.Add(new LiveChannel(
                StreamId: id,
                Name: JsonRead.Text(item, "name") ?? $"Canal {id}",
                Number: JsonRead.Long(item, "num"),
                CategoryId: primary,
                LogoUrl: JsonRead.Text(item, "stream_icon"),
                EpgChannelId: JsonRead.Text(item, "epg_channel_id"),
                HasArchive: JsonRead.Long(item, "tv_archive") > 0)
            {
                ExtraCategoryIds = cats.Where(c => c != primary).Distinct().ToList(),
            });
        }
        return list;
    }

    // ---- Movies and series (VOD) ---------------------------------------------------------------

    public async Task<IReadOnlyList<VodCategory>> GetMovieCategoriesAsync(CancellationToken ct = default)
    {
        using var doc = await GetJsonAsync(ApiUrl("get_vod_categories"), null, ct);
        return VodParser.Categories(doc);
    }

    public async Task<IReadOnlyList<VodCategory>> GetSeriesCategoriesAsync(CancellationToken ct = default)
    {
        using var doc = await GetJsonAsync(ApiUrl("get_series_categories"), null, ct);
        return VodParser.Categories(doc);
    }

    /// <summary>Every movie of the account in one request (tens of megabytes on big accounts).</summary>
    public async Task<IReadOnlyList<Movie>> GetAllMoviesAsync(IProgress<long>? bytesReceived = null, CancellationToken ct = default)
    {
        using var doc = await GetJsonAsync(ApiUrl("get_vod_streams"), bytesReceived, ct);
        return VodParser.Movies(doc, null);
    }

    public async Task<IReadOnlyList<Movie>> GetMoviesAsync(string categoryId, CancellationToken ct = default)
    {
        using var doc = await GetJsonAsync(ApiUrl("get_vod_streams") + "&category_id=" + Uri.EscapeDataString(categoryId), null, ct);
        return VodParser.Movies(doc, categoryId);
    }

    /// <summary>Every series of the account in one request.</summary>
    public async Task<IReadOnlyList<Series>> GetAllSeriesAsync(IProgress<long>? bytesReceived = null, CancellationToken ct = default)
    {
        using var doc = await GetJsonAsync(ApiUrl("get_series"), bytesReceived, ct);
        return VodParser.SeriesList(doc, null);
    }

    public async Task<IReadOnlyList<Series>> GetSeriesAsync(string categoryId, CancellationToken ct = default)
    {
        using var doc = await GetJsonAsync(ApiUrl("get_series") + "&category_id=" + Uri.EscapeDataString(categoryId), null, ct);
        return VodParser.SeriesList(doc, categoryId);
    }

    /// <summary>Plot, cast, duration and the like of one movie (get_vod_info). Null when the panel has nothing.</summary>
    public async Task<MovieDetails?> GetMovieDetailsAsync(long movieId, CancellationToken ct = default)
    {
        var id = movieId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        using var doc = await GetJsonAsync(ApiUrl("get_vod_info") + "&vod_id=" + id, null, ct);
        return VodParser.MovieInfo(doc);
    }

    /// <summary>Details and episodes of one series (get_series_info). Null when the panel has nothing.</summary>
    public async Task<SeriesDetails?> GetSeriesDetailsAsync(long seriesId, string? seriesName = null, CancellationToken ct = default)
    {
        var id = seriesId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        using var doc = await GetJsonAsync(ApiUrl("get_series_info") + "&series_id=" + id, null, ct);
        return VodParser.SeriesInfo(doc, seriesName);
    }

    public string MovieUrl(Movie movie, string? extension = null) =>
        $"{Account.Server}/movie/{Uri.EscapeDataString(Account.Username)}/{Uri.EscapeDataString(Account.Password)}/" +
        $"{movie.StreamId}.{extension ?? movie.Extension ?? "mp4"}";

    public string EpisodeUrl(Episode episode) =>
        $"{Account.Server}/series/{Uri.EscapeDataString(Account.Username)}/{Uri.EscapeDataString(Account.Password)}/" +
        $"{episode.Id}.{episode.Extension}";

    public string LiveStreamUrl(LiveChannel channel, string extension) =>
        $"{Account.Server}/live/{Uri.EscapeDataString(Account.Username)}/{Uri.EscapeDataString(Account.Password)}/{channel.StreamId}.{extension}";

    /// <summary>
    /// MPEG-TS goes straight to the decoder with no playlist round trips, so it is preferred.
    /// HLS (m3u8) is used only when the panel does not allow TS for this account.
    /// </summary>
    public static string PickLiveExtension(AccountInfo info)
    {
        var formats = info.AllowedOutputFormats;
        if (formats.Count == 0 || formats.Contains("ts", StringComparer.OrdinalIgnoreCase)) return "ts";
        if (formats.Contains("m3u8", StringComparer.OrdinalIgnoreCase)) return "m3u8";
        return "ts";
    }

    private string ApiUrl(string? action)
    {
        var url = $"{Account.Server}/player_api.php?username={Uri.EscapeDataString(Account.Username)}" +
                  $"&password={Uri.EscapeDataString(Account.Password)}";
        return action is null ? url : url + "&action=" + action;
    }

    /// <summary>Returns null when the body is empty.</summary>
    private async Task<JsonDocument?> GetJsonAsync(string url, IProgress<long>? bytesReceived, CancellationToken ct)
    {
        HttpResponseMessage response;
        try
        {
            response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        }
        catch (TaskCanceledException e) when (!ct.IsCancellationRequested)
        {
            throw new XtreamException(XtreamErrorKind.Timeout,
                "O servidor demorou demais para responder. Tente de novo em instantes.", e);
        }
        catch (HttpRequestException e)
        {
            throw new XtreamException(XtreamErrorKind.Network,
                "Não consegui conectar ao servidor. Confira o endereço, a porta e a internet.", e);
        }

        using (response)
        {
            switch (response.StatusCode)
            {
                case HttpStatusCode.Unauthorized:
                    throw new XtreamException(XtreamErrorKind.InvalidCredentials, "Usuário ou senha incorretos.");
                case HttpStatusCode.Forbidden:
                    throw new XtreamException(XtreamErrorKind.AccessDenied,
                        "O servidor recusou o acesso. Pode ser usuário ou senha errados, assinatura vencida " +
                        "ou bloqueio do provedor.");
            }

            if (!response.IsSuccessStatusCode)
            {
                throw new XtreamException(XtreamErrorKind.ServerError,
                    $"O servidor respondeu com erro {(int)response.StatusCode}. Tente de novo em instantes.");
            }

            byte[] body;
            try
            {
                body = await ReadBodyAsync(response.Content, bytesReceived, ct);
            }
            catch (TaskCanceledException e) when (!ct.IsCancellationRequested)
            {
                throw new XtreamException(XtreamErrorKind.Timeout,
                    "O servidor demorou demais para mandar a lista. Tente de novo em instantes.", e);
            }
            catch (Exception e) when (e is HttpRequestException or IOException)
            {
                throw new XtreamException(XtreamErrorKind.Network,
                    "A conexão caiu enquanto a lista chegava. Tente de novo.", e);
            }

            if (body.AsSpan().Trim(" \t\r\n"u8).IsEmpty) return null;

            try
            {
                return JsonDocument.Parse(body);
            }
            catch (JsonException e)
            {
                throw new XtreamException(XtreamErrorKind.NotXtream,
                    "O servidor respondeu, mas não como um Xtream Codes. Confira o endereço e a porta.", e);
            }
        }
    }

    private static async Task<byte[]> ReadBodyAsync(HttpContent content, IProgress<long>? bytesReceived, CancellationToken ct)
    {
        if (bytesReceived is null) return await content.ReadAsByteArrayAsync(ct);

        await using var stream = await content.ReadAsStreamAsync(ct);
        using var body = new MemoryStream(content.Headers.ContentLength is > 0 and < int.MaxValue
            ? (int)content.Headers.ContentLength.Value
            : 1 << 20);
        var chunk = new byte[1 << 16];
        long total = 0, lastReported = 0;
        int read;
        while ((read = await stream.ReadAsync(chunk, ct)) > 0)
        {
            body.Write(chunk, 0, read);
            total += read;
            if (total - lastReported >= 256 * 1024)
            {
                bytesReceived.Report(total);
                lastReported = total;
            }
        }
        bytesReceived.Report(total);
        return body.ToArray();
    }
}
