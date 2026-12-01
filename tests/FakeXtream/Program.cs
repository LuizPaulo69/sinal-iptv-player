// A pretend Xtream Codes panel for testing the app without a real subscription.
//
//   dotnet run --project tests/FakeXtream -- <media folder> [--porta 8099] [--so-hls] [--atraso 600]
//
// Login: usuário "teste", senha "teste123". The media folder comes from gerar-midia.sh.
// Streams are sent at the pace of a live channel (with a 2 s head start, like real servers) and the
// video repeats forever, so a channel never "ends" unless a test channel is made to.
// Categories: 1 = format tests (H.264, H.265 + AC3, MPEG-2, a 404, one that never answers, one only
//                 in HLS, one that answers 403, two audio tracks, one that drops once and comes back,
//                 one that freezes, one that drops and never comes back),
//             2 = 5000 channels with logos (some logos broken, slow or on a dead host),
//             3 = empty.
// Movies and series: see the block before MovieInfo at the end (filme.mkv, filme.mp4 and
// episodio.mp4 from gerar-midia.sh, served with byte ranges so the player can seek).
// GET /_reset clears the per-channel connection counters (the "drops once" channels).
// --so-hls makes the account allow only m3u8, so the app has to use HLS.
//
// Programme guide: xmltv.php has every channel for --guia-dias days (3 by default), except that in
// the 5000-channel category every 7th channel has no epg id and a name ending in " HD" (it matches the
// guide only by name), every 13th has an id the guide does not have (only get_short_epg and
// get_simple_data_table know it) and every 97th has no guide anywhere. Channel 102 leaves some
// programme ends out and 103 writes its times in +0100. --guia-gzip sends the guide gzipped and
// --sem-guia makes xmltv.php answer 404.

using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Compression;
using System.Security;
using System.Text;
using System.Text.Json.Nodes;

var mediaDir = Path.GetFullPath(args.FirstOrDefault(a => !a.StartsWith("--")) ?? "media");
var port = int.TryParse(Option("--porta"), out var p) ? p : 8099;
var listDelay = int.TryParse(Option("--atraso"), out var d) ? d : 600;
var hlsOnly = args.Contains("--so-hls");
var guideDays = int.TryParse(Option("--guia-dias"), out var gd) && gd > 0 ? gd : 3;
var guideGzip = args.Contains("--guia-gzip");
var noGuide = args.Contains("--sem-guia");
const string User = "teste", Pass = "teste123";
const double MediaSeconds = 60;
const int MovieCount = 2440, SeriesCount = 300;
(string Id, string Name)[] MovieCategories =
    [("101", "Lançamentos"), ("102", "Ação"), ("103", "Comédia"), ("104", "Drama"), ("105", "Documentários"), ("106", "Infantil")];
(string Id, string Name)[] SeriesCategories = [("201", "Séries nacionais"), ("202", "Séries internacionais"), ("203", "Animação")];
var baseUrl = $"http://127.0.0.1:{port}";

var formatChannels = new (long Id, string Name, string? File)[]
{
    (101, "Teste H.264 + AAC", "h264_aac.ts"),
    (102, "Teste H.265 + AC3 (o que falha no IPTVnator)", "hevc_ac3.ts"),
    (103, "Teste MPEG-2 + MP2 (como TV aberta)", "mpeg2_mp2.ts"),
    (104, "Canal fora do ar (404)", null),
    (105, "Canal que não responde", "TRAVA"),
    (106, "Teste só em HLS (404 no .ts)", "SO_HLS"),
    (107, "Canal que recusa (403)", "RECUSA"),
    (108, "Dois áudios (português e inglês)", "dois_audios.ts"),
    (109, "Cai uma vez e volta", "CAI_UMA_VEZ"),
    (110, "Congela depois de 8 s", "CONGELA"),
    (111, "Cai e não volta", "CAI_E_SOME"),
};

var connections = new ConcurrentDictionary<long, int>();
var mediaCache = new ConcurrentDictionary<string, byte[]>();
var guideCache = new ConcurrentDictionary<string, byte[]>(); // one guide per UTC day
var guideLock = new SemaphoreSlim(1, 1);

var builder = WebApplication.CreateSlimBuilder(args);
builder.Logging.SetMinimumLevel(LogLevel.Warning);
var app = builder.Build();

app.MapGet("/_reset", () =>
{
    connections.Clear();
    return Results.Text("ok");
});

// A stand-in for GitHub's "latest release", for the app's update notice (--atualizacoes in the self-test):
// always a version far ahead of the app. Without a User-Agent it refuses, like GitHub.
app.MapGet("/_github/releases/latest", (HttpContext ctx) =>
    string.IsNullOrEmpty(ctx.Request.Headers.UserAgent)
        ? Results.StatusCode(403)
        : Results.Text("""
            {"tag_name":"v9.9.9","name":"Sinal IPTV Player 9.9.9","draft":false,"prerelease":false,
             "html_url":"https://github.com/LuizPaulo69/sinal-iptv-player/releases/tag/v9.9.9"}
            """, "application/json"));

app.MapGet("/player_api.php", async (HttpContext ctx) =>
{
    var q = ctx.Request.Query;
    if (q["username"] != User || q["password"] != Pass)
        return Results.Text("""{"user_info":{"auth":0}}""", "application/json");

    var action = q["action"].ToString();
    Console.WriteLine($"api {(action == "" ? "login" : action)} {q["category_id"]}");
    switch (action)
    {
        case "":
            var formats = hlsOnly ? """["m3u8"]""" : """["m3u8","ts"]""";
            var exp = DateTimeOffset.UtcNow.AddDays(95).ToUnixTimeSeconds();
            var clock = DateTimeOffset.UtcNow;
            return Results.Text($$"""
                {"user_info":{"username":"{{User}}","auth":1,"status":"Active","exp_date":"{{exp}}","is_trial":"0",
                 "active_cons":"0","max_connections":"1","allowed_output_formats":{{formats}} },
                 "server_info":{"url":"localhost","port":"{{port}}","server_protocol":"http","timezone":"UTC",
                  "timestamp_now":{{clock.ToUnixTimeSeconds()}},"time_now":"{{clock:yyyy-MM-dd HH:mm:ss}}"} }
                """, "application/json");

        case "get_short_epg":
        case "get_simple_data_table":
        {
            long.TryParse(q["stream_id"], out var streamId);
            var full = action == "get_simple_data_table";
            var limit = int.TryParse(q["limit"], out var l) && l > 0 ? l : 4;
            var now = DateTimeOffset.UtcNow;
            var listings = new JsonArray();
            if (Guide(streamId) is { InApi: true })
            {
                var items = Programmes(streamId, full ? now.AddHours(-3) : now, now.AddDays(1));
                if (!full) items = items.Take(limit);
                var n = 0;
                foreach (var (start, stop, title, desc) in items)
                {
                    listings.Add(new JsonObject
                    {
                        ["id"] = $"{streamId}{n++}",
                        ["epg_id"] = "1",
                        ["title"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(title)),
                        ["lang"] = "pt",
                        ["start"] = start.ToString("yyyy-MM-dd HH:mm:ss"),
                        ["end"] = stop.ToString("yyyy-MM-dd HH:mm:ss"),
                        ["description"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(desc)),
                        ["channel_id"] = Guide(streamId)!.EpgId ?? "",
                        ["start_timestamp"] = start.ToUnixTimeSeconds().ToString(),
                        ["stop_timestamp"] = stop.ToUnixTimeSeconds().ToString(),
                        ["now_playing"] = start <= now && now < stop ? 1 : 0,
                        ["has_archive"] = 0,
                    });
                }
            }
            return Results.Text(new JsonObject { ["epg_listings"] = listings }.ToJsonString(), "application/json");
        }

        case "get_live_categories":
            await Task.Delay(listDelay / 2);
            return Results.Text("""
                [{"category_id":"1","category_name":"Testes de formato","parent_id":0},
                 {"category_id":2,"category_name":"Muitos canais (5000)","parent_id":0},
                 {"category_id":"3","category_name":"Categoria vazia","parent_id":0}]
                """, "application/json");

        case "get_live_streams":
            await Task.Delay(listDelay);
            var cat = q["category_id"].ToString();
            var list = new JsonArray();
            if (cat is "" or "1")
            {
                var n = 1;
                foreach (var ch in formatChannels)
                    list.Add(Channel(n++, ch.Id, ch.Name, "1", $"{baseUrl}/logos/{ch.Id % 20}.png", Guide(ch.Id)!.EpgId));
            }
            if (cat is "" or "2")
            {
                for (var i = 1; i <= 5000; i++)
                {
                    var id = 1000 + i;
                    var logo = (i % 200) switch
                    {
                        0 => "http://10.255.255.1/logo.png", // nobody answers there
                        _ when i % 50 == 0 => $"{baseUrl}/logos/lento/{i % 20}.png",
                        _ when i % 10 == 0 => $"{baseUrl}/logos/quebrado-{i}.png",
                        _ => $"{baseUrl}/logos/{i % 20}.png?c={i}",
                    };
                    var guide = Guide(id)!;
                    list.Add(Channel(i, id, guide.ListName, "2", logo, guide.EpgId));
                }
            }
            return Results.Text(list.ToJsonString(), "application/json");

        case "get_vod_categories":
            return Results.Text(CategoriesJson(MovieCategories), "application/json");

        case "get_series_categories":
            return Results.Text(CategoriesJson(SeriesCategories), "application/json");

        case "get_vod_streams":
        {
            await Task.Delay(listDelay);
            var only = q["category_id"].ToString();
            var movies = new JsonArray();
            for (var i = 1; i <= MovieCount; i++)
            {
                if (only != "" && !MovieCategoryIds(i).Contains(only)) continue;
                movies.Add(MovieRow(i));
            }
            return Results.Text(movies.ToJsonString(), "application/json");
        }

        case "get_series":
        {
            await Task.Delay(listDelay);
            var only = q["category_id"].ToString();
            var series = new JsonArray();
            for (var j = 1; j <= SeriesCount; j++)
            {
                if (only != "" && SeriesCategory(j) != only) continue;
                series.Add(SeriesRow(j));
            }
            return Results.Text(series.ToJsonString(), "application/json");
        }

        case "get_vod_info":
            long.TryParse(q["vod_id"], out var vodId);
            await Task.Delay(150);
            return Results.Text(MovieInfo(vodId), "application/json");

        case "get_series_info":
            long.TryParse(q["series_id"], out var seriesId);
            await Task.Delay(150);
            return Results.Text(SeriesInfo(seriesId), "application/json");

        default:
            return Results.Text("[]", "application/json");
    }
});

// Movies and episodes are whole files: VLC asks for byte ranges to seek.
app.MapGet("/movie/{user}/{pass}/{file}", (string user, string pass, string file) =>
{
    if (user != User || pass != Pass) return Results.StatusCode(401);
    var ext = Path.GetExtension(file).TrimStart('.');
    if (!long.TryParse(Path.GetFileNameWithoutExtension(file), out var id) || id == 20013) return Results.NotFound();
    Console.WriteLine($"filme {file}");
    var path = Path.Combine(mediaDir, ext == "mp4" ? "filme.mp4" : "filme.mkv");
    return File.Exists(path)
        ? Results.File(path, ext == "mp4" ? "video/mp4" : "video/x-matroska", enableRangeProcessing: true)
        : Results.NotFound();
});

app.MapGet("/series/{user}/{pass}/{file}", (string user, string pass, string file) =>
{
    if (user != User || pass != Pass) return Results.StatusCode(401);
    Console.WriteLine($"episódio {file}");
    var path = Path.Combine(mediaDir, "episodio.mp4");
    return File.Exists(path) ? Results.File(path, "video/mp4", enableRangeProcessing: true) : Results.NotFound();
});

app.MapGet("/capas/{file}", (string file) =>
{
    var path = Path.Combine(mediaDir, "capas", file);
    return File.Exists(path) ? Results.File(path, "image/png") : Results.NotFound();
});

app.MapGet("/fundos/{file}", (string file) =>
{
    var path = Path.Combine(mediaDir, "fundos", file);
    return File.Exists(path) ? Results.File(path, "image/png") : Results.NotFound();
});

app.MapGet("/xmltv.php", async (HttpContext ctx) =>
{
    var q = ctx.Request.Query;
    if (q["username"] != User || q["password"] != Pass) return Results.StatusCode(401);
    Console.WriteLine("guia xmltv");
    if (noGuide) return Results.NotFound();

    await Task.Delay(1000); // real panels take a while to put a big guide together
    var day = DateTime.UtcNow.ToString("yyyyMMdd");
    byte[] bytes;
    await guideLock.WaitAsync();
    try
    {
        bytes = guideCache.GetOrAdd(day, _ => BuildXmltv());
    }
    finally
    {
        guideLock.Release();
    }
    return guideGzip ? Results.Bytes(Gzip(bytes), "application/octet-stream") : Results.Bytes(bytes, "application/xml");
});

app.MapGet("/logos/{file}", (string file) =>
{
    var path = Path.Combine(mediaDir, "logos", file);
    return File.Exists(path) ? Results.File(path, "image/png") : Results.NotFound();
});

app.MapGet("/logos/lento/{file}", async (string file) =>
{
    await Task.Delay(3000);
    var path = Path.Combine(mediaDir, "logos", file);
    return File.Exists(path) ? Results.File(path, "image/png") : Results.NotFound();
});

app.MapGet("/live/{user}/{pass}/{file}", async (string user, string pass, string file, HttpContext ctx) =>
{
    if (user != User || pass != Pass) return Results.StatusCode(401);
    Console.WriteLine($"stream {file}");

    // HLS segments are requested relative to the playlist, so they land here too.
    var hlsPath = Path.Combine(mediaDir, "hls", file);
    if (file.EndsWith(".ts") && File.Exists(hlsPath)) return Results.File(hlsPath, "video/mp2t");

    var name = Path.GetFileNameWithoutExtension(file);
    var ext = Path.GetExtension(file).TrimStart('.');
    if (!long.TryParse(name, out var id)) return Results.NotFound();

    string? media = id > 1000 ? "h264_aac.ts" : formatChannels.FirstOrDefault(c => c.Id == id).File;
    if (media is null) return Results.NotFound();
    if (media == "RECUSA") return Results.StatusCode(403);
    if (media == "TRAVA")
    {
        await Task.Delay(Timeout.Infinite, ctx.RequestAborted).ContinueWith(_ => { });
        return Results.Empty;
    }

    var connection = connections.AddOrUpdate(id, 1, (_, c) => c + 1);
    TimeSpan? dropAfter = null, freezeAfter = null;
    switch (media)
    {
        case "CAI_UMA_VEZ":
            if (connection == 1) dropAfter = TimeSpan.FromSeconds(8);
            media = "h264_aac.ts";
            break;
        case "CAI_E_SOME":
            if (connection > 1) return Results.NotFound();
            dropAfter = TimeSpan.FromSeconds(8);
            media = "h264_aac.ts";
            break;
        case "CONGELA":
            freezeAfter = TimeSpan.FromSeconds(8);
            media = "h264_aac.ts";
            break;
    }

    var onlyHls = media == "SO_HLS";
    if (onlyHls) media = "h264_aac.ts";

    if (ext == "m3u8")
    {
        var playlist = Path.Combine(mediaDir, "hls", Path.GetFileNameWithoutExtension(media) + ".m3u8");
        return File.Exists(playlist) ? Results.File(playlist, "application/vnd.apple.mpegurl") : Results.NotFound();
    }
    if (onlyHls) return Results.NotFound();
    if (hlsOnly) return Results.StatusCode(403);

    var path = Path.Combine(mediaDir, media);
    if (!File.Exists(path)) return Results.NotFound();
    await StreamLiveAsync(ctx, mediaCache.GetOrAdd(path, File.ReadAllBytes), dropAfter, freezeAfter);
    return Results.Empty;
});

Console.WriteLine($"Xtream de teste em {baseUrl} (usuário {User}, senha {Pass}), mídia em {mediaDir}{(hlsOnly ? ", só HLS" : "")}");
app.Run(baseUrl);

// Sends the file at the pace it plays (after a 2 s head start) and starts over at the end, like a
// live channel. dropAfter closes the connection abruptly; freezeAfter stops sending but keeps it open.
static async Task StreamLiveAsync(HttpContext ctx, byte[] bytes, TimeSpan? dropAfter, TimeSpan? freezeAfter)
{
    var ct = ctx.RequestAborted;
    ctx.Response.ContentType = "video/mp2t";
    var bytesPerSecond = bytes.Length / MediaSeconds;
    var headStart = (long)(bytesPerSecond * 2);
    var clock = Stopwatch.StartNew();
    long sent = 0;
    var position = 0;
    try
    {
        while (!ct.IsCancellationRequested)
        {
            if (dropAfter is { } drop && clock.Elapsed > drop)
            {
                ctx.Abort();
                return;
            }
            if (freezeAfter is { } freeze && clock.Elapsed > freeze)
            {
                await Task.Delay(Timeout.Infinite, ct);
            }

            var allowed = headStart + (long)(bytesPerSecond * clock.Elapsed.TotalSeconds) - sent;
            if (allowed <= 0)
            {
                await Task.Delay(20, ct);
                continue;
            }
            var count = (int)Math.Min(Math.Min(allowed, 64 * 1024), bytes.Length - position);
            await ctx.Response.Body.WriteAsync(bytes.AsMemory(position, count), ct);
            await ctx.Response.Body.FlushAsync(ct);
            position += count;
            sent += count;
            if (position >= bytes.Length) position = 0; // the "live" channel goes on
        }
    }
    catch (OperationCanceledException)
    {
        // the player closed the connection
    }
}

JsonObject Channel(int num, long id, string name, string cat, string logo, string? epg) => new()
{
    ["num"] = num,
    ["name"] = name,
    ["stream_type"] = "live",
    ["stream_id"] = id,
    ["stream_icon"] = logo,
    ["epg_channel_id"] = epg,
    ["added"] = "1700000000",
    ["category_id"] = cat,
    ["tv_archive"] = 0,
};

// Who has a guide, and where. XmltvId/XmltvName are what the XMLTV file calls the channel.
GuideInfo? Guide(long id)
{
    if (id is > 100 and < 200)
    {
        var name = formatChannels.FirstOrDefault(c => c.Id == id).Name;
        if (name is null) return null;
        return id == 104
            ? new GuideInfo(name, null, null, null, false)
            : new GuideInfo(name, $"teste{id}", $"teste{id}", name, true);
    }
    if (id is < 1001 or > 6000) return null;
    var i = (int)(id - 1000);
    var plain = $"Canal de volume {i:0000}";
    if (i % 97 == 0) return new GuideInfo(plain, null, null, null, false);
    if (i % 13 == 0) return new GuideInfo(plain, $"semguia{i}", null, null, true);
    if (i % 7 == 0) return new GuideInfo(plain + " HD", "", $"vol{i}", plain, true);
    return new GuideInfo(plain, $"vol{i}", $"vol{i}", plain, true);
}

// A day's worth of made-up programmes per channel, the same on every request of that UTC day.
IEnumerable<(DateTimeOffset Start, DateTimeOffset Stop, string Title, string Desc)> Programmes(long id, DateTimeOffset from, DateTimeOffset until)
{
    int[] lengths = [30, 45, 60, 60, 90, 120];
    string[] titles =
    [
        "Jornal da Manhã", "Futebol: Real Planalto x Atlético Cerrado", "Mesa Redonda", "Desenhos da Tarde",
        "Cinema em Casa", "Documentário: Rios do Cerrado", "Música ao Vivo", "Gols da Rodada", "Culinária Fácil",
        "Jornal & Cia", "Série: A Volta", "Basquete: Liga Nacional", "Vôlei: Liga Nacional feminina",
        "Programa de Auditório", "Clássicos do Cinema", "Viagem pelo Brasil", "Debate da Noite", "Tênis: Aberto da Serra",
    ];
    var t = new DateTimeOffset(DateTime.UtcNow.Date, TimeSpan.Zero).AddHours(-12);
    var seed = (int)(id % 1000);
    var n = 0;
    while (t < until)
    {
        var stop = t.AddMinutes(lengths[(seed + n * 7) % lengths.Length]);
        var title = titles[(seed * 3 + n) % titles.Length] + (n % 5 == 0 ? $" — episódio {n}" : "");
        if (stop > from)
            yield return (t, stop, title, $"{title}. Programa {n} do canal de teste {id}, com uma descrição longa o bastante para quebrar em duas linhas na tela do app.");
        t = stop;
        n++;
    }
}

byte[] BuildXmltv()
{
    var clock = Stopwatch.StartNew();
    var until = DateTimeOffset.UtcNow.AddDays(guideDays);
    var from = DateTimeOffset.MinValue;
    var ids = formatChannels.Select(c => c.Id).Concat(Enumerable.Range(1001, 5000).Select(i => (long)i)).ToList();
    var sb = new StringBuilder(64 << 20);
    sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<tv generator-info-name=\"FakeXtream\">\n");
    foreach (var id in ids)
    {
        if (Guide(id) is not { XmltvId: { } xid, XmltvName: { } xname }) continue;
        sb.Append("<channel id=\"").Append(xid).Append("\"><display-name>").Append(Esc(xname)).Append("</display-name></channel>\n");
    }
    var count = 0;
    foreach (var id in ids)
    {
        if (Guide(id) is not { XmltvId: { } xid }) continue;
        var n = 0;
        foreach (var (start, stop, title, desc) in Programmes(id, from, until))
        {
            var withStop = !(id == 102 && n++ % 5 == 2);
            sb.Append("<programme start=\"").Append(XmltvTime(id, start)).Append('"');
            if (withStop) sb.Append(" stop=\"").Append(XmltvTime(id, stop)).Append('"');
            sb.Append(" channel=\"").Append(xid).Append("\"><title lang=\"pt\">").Append(Esc(title))
              .Append("</title><desc lang=\"pt\">").Append(Esc(desc)).Append("</desc></programme>\n");
            count++;
        }
    }
    sb.Append("</tv>\n");
    var bytes = Encoding.UTF8.GetBytes(sb.ToString());
    Console.WriteLine($"guia montado: {count} programas, {bytes.Length / (1024 * 1024)} MB em {clock.ElapsedMilliseconds} ms");
    return bytes;
}

// ---- Movies and series ----------------------------------------------------------------------
//
// 2440 movies (ids 20001-22440) in 5 genres; every 40th is also a launch (category 101, through
// category_ids). 20013 is off the air (404) and 20007 has no details. Every 97th poster is broken.
// 300 series (ids 30001-30300) with 1 to 4 seasons of 6 to 10 episodes. Series 30002 sends its
// episodes as one array per season, 30004 as one flat list, and 30003 has no episodes.

string CategoriesJson((string Id, string Name)[] list) =>
    new JsonArray(list.Select(c => (JsonNode)new JsonObject { ["category_id"] = c.Id, ["category_name"] = c.Name, ["parent_id"] = 0 }).ToArray())
        .ToJsonString();

string MovieGenre(int i) => i <= 800 ? "102" : i <= 1400 ? "103" : i <= 1900 ? "104" : i <= 2200 ? "105" : "106";

string[] MovieCategoryIds(int i) => i % 40 == 0 ? [MovieGenre(i), "101"] : [MovieGenre(i)];

string MovieName(int i)
{
    string[] a = ["O Último", "A Noite", "O Segredo", "A Volta", "O Caminho", "A Cidade", "O Silêncio", "A Fuga", "O Sinal", "A Estrada"];
    string[] b = ["do Cerrado", "em Planalto", "da Serra", "do Norte", "sem Fim", "de Vidro", "Perdido", "das Águas", "do Tempo", "Final"];
    var n = i - 1;
    var sequel = n / 100 > 0 ? $" {n / 100 + 1}" : "";
    return $"{a[n % 10]} {b[n / 10 % 10]}{sequel} ({1980 + i % 45})";
}

string Poster(int n) => n % 97 == 0 ? $"{baseUrl}/capas/quebrada-{n}.png" : $"{baseUrl}/capas/{n % 24}.png";

string Backdrop(int n) => $"{baseUrl}/fundos/{n % 6}.png";

JsonObject MovieRow(int i)
{
    var ids = MovieCategoryIds(i);
    return new JsonObject
    {
        ["num"] = i,
        ["name"] = MovieName(i),
        ["stream_type"] = "movie",
        ["stream_id"] = 20000 + i,
        ["stream_icon"] = Poster(i),
        ["rating"] = (5 + i * 7 % 50 / 10.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture),
        ["added"] = (1_700_000_000L + i * 3600L).ToString(),
        ["category_id"] = ids[0],
        ["category_ids"] = new JsonArray(ids.Select(c => (JsonNode)int.Parse(c)).ToArray()),
        ["container_extension"] = i % 3 == 0 ? "mp4" : "mkv",
        ["custom_sid"] = "",
        ["direct_source"] = "",
    };
}

string MovieInfo(long id)
{
    var i = (int)(id - 20000);
    if (i is < 1 or > MovieCount) return "[]";
    var data = new JsonObject
    {
        ["stream_id"] = id,
        ["name"] = MovieName(i),
        ["added"] = (1_700_000_000L + i * 3600L).ToString(),
        ["category_id"] = MovieGenre(i),
        ["container_extension"] = i % 3 == 0 ? "mp4" : "mkv",
    };
    if (i == 7) return new JsonObject { ["info"] = new JsonArray(), ["movie_data"] = data }.ToJsonString();
    var genre = MovieCategories.First(c => c.Id == MovieGenre(i)).Name;
    var minutes = 90 + i % 60;
    var info = new JsonObject
    {
        ["name"] = MovieName(i),
        ["o_name"] = $"Test Movie {i}",
        ["movie_image"] = Poster(i),
        ["cover_big"] = Poster(i),
        ["backdrop_path"] = new JsonArray(Backdrop(i)),
        ["plot"] = $"{MovieName(i)} é um filme de teste do painel falso. Uma história inventada, com começo, meio e fim, " +
                   "longa o bastante para ocupar duas ou três linhas na página do filme.",
        ["genre"] = genre,
        ["director"] = $"Diretora Número {i % 7 + 1}",
        ["cast"] = $"Ator Um, Atriz Dois, Ator {i % 9 + 3}",
        ["releasedate"] = $"{1980 + i % 45}-05-{1 + i % 28:00}",
        ["duration_secs"] = minutes * 60,
        ["duration"] = $"{minutes / 60:00}:{minutes % 60:00}:00",
        ["rating"] = (5 + i * 7 % 50 / 10.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture),
        ["country"] = "Brasil",
        ["youtube_trailer"] = i % 5 == 0 ? "SinalTeste1" : "",
    };
    return new JsonObject { ["info"] = info, ["movie_data"] = data }.ToJsonString();
}

string SeriesCategory(int j) => j <= 60 ? "201" : j <= 240 ? "202" : "203";

string SeriesName(int j)
{
    string[] names = ["A Volta", "Os Vizinhos", "Plantão", "Fronteira", "Cerrado", "O Prédio", "Herança", "Linha Direta", "Maré Alta", "Sinais"];
    var n = j - 1;
    return n / 10 > 0 ? $"{names[n % 10]} {n / 10 + 1}" : names[n % 10];
}

JsonObject SeriesRow(int j) => new()
{
    ["num"] = j,
    ["name"] = SeriesName(j),
    ["series_id"] = 30000 + j,
    ["cover"] = Poster(j + 7),
    ["plot"] = $"{SeriesName(j)} é uma série de teste do painel falso.",
    ["cast"] = "Atriz Um, Ator Dois",
    ["director"] = "Diretor Três",
    ["genre"] = SeriesCategories.First(c => c.Id == SeriesCategory(j)).Name,
    ["releaseDate"] = $"{2000 + j % 25}-03-10",
    ["last_modified"] = (1_700_000_000L + j * 7200L).ToString(),
    ["rating"] = (6 + j % 40 / 10.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture),
    ["rating_5based"] = 3.5,
    ["backdrop_path"] = new JsonArray(Backdrop(j)),
    ["youtube_trailer"] = "",
    ["episode_run_time"] = "45",
    ["category_id"] = SeriesCategory(j),
};

string SeriesInfo(long id)
{
    var j = (int)(id - 30000);
    if (j is < 1 or > SeriesCount) return "[]";
    var name = SeriesName(j);
    var seasons = 1 + j % 4;
    var perSeason = 6 + j % 5;
    string[] titles = ["Piloto", "O Encontro", "Recomeço", "Sem Volta", "A Carta", "Fogo Cruzado", "O Acordo", "Tempestade", "Despedida", "Final"];

    JsonObject Episode(int s, int e) => new()
    {
        ["id"] = (4_000_000L + j * 1000L + s * 100L + e).ToString(),
        ["episode_num"] = e,
        ["title"] = $"{name} - S{s:00}E{e:00} - {titles[(e - 1) % titles.Length]}",
        ["container_extension"] = "mp4",
        ["info"] = new JsonObject
        {
            ["movie_image"] = Backdrop(j + s + e),
            ["plot"] = $"Episódio {e} da temporada {s} de {name}.",
            ["duration_secs"] = 2700,
            ["duration"] = "00:45:00",
            ["releasedate"] = $"{2000 + j % 25}-0{1 + s % 9}-{1 + e:00}",
            ["rating"] = 7,
        },
        ["season"] = s,
        ["custom_sid"] = "",
        ["added"] = "1700000000",
        ["direct_source"] = "",
    };

    var seasonList = new JsonArray();
    for (var s = 1; s <= seasons; s++)
    {
        seasonList.Add(new JsonObject
        {
            ["air_date"] = $"{2000 + j % 25}-03-10",
            ["episode_count"] = perSeason,
            ["id"] = j * 10 + s,
            ["name"] = $"Temporada {s}",
            ["overview"] = "",
            ["season_number"] = s,
            ["cover"] = Poster(j + s),
            ["cover_big"] = Poster(j + s),
        });
    }

    JsonNode episodes;
    switch (j)
    {
        case 3:
            episodes = new JsonArray();
            break;
        case 2:
        {
            var outer = new JsonArray();
            for (var s = 1; s <= seasons; s++)
                outer.Add(new JsonArray(Enumerable.Range(1, perSeason).Select(e => (JsonNode)Episode(s, e)).ToArray()));
            episodes = outer;
            break;
        }
        case 4:
        {
            var flat = new JsonArray();
            for (var s = seasons; s >= 1; s--)
                for (var e = perSeason; e >= 1; e--) flat.Add(Episode(s, e));
            episodes = flat;
            break;
        }
        default:
        {
            var bySeason = new JsonObject();
            for (var s = 1; s <= seasons; s++)
                bySeason[s.ToString()] = new JsonArray(Enumerable.Range(1, perSeason).Select(e => (JsonNode)Episode(s, e)).ToArray());
            episodes = bySeason;
            break;
        }
    }

    var info = new JsonObject
    {
        ["name"] = name,
        ["cover"] = Poster(j + 7),
        ["plot"] = $"{name} é uma série de teste do painel falso, com {seasons} temporada(s) de {perSeason} episódios.",
        ["cast"] = "Atriz Um, Ator Dois",
        ["director"] = "Diretor Três",
        ["genre"] = SeriesCategories.First(c => c.Id == SeriesCategory(j)).Name,
        ["releaseDate"] = $"{2000 + j % 25}-03-10",
        ["rating"] = (6 + j % 40 / 10.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture),
        ["backdrop_path"] = new JsonArray(Backdrop(j)),
        ["youtube_trailer"] = "",
        ["category_id"] = SeriesCategory(j),
    };
    return new JsonObject { ["seasons"] = seasonList, ["info"] = info, ["episodes"] = episodes }.ToJsonString();
}

static string XmltvTime(long id, DateTimeOffset t) => id == 103
    ? t.ToOffset(TimeSpan.FromHours(1)).ToString("yyyyMMddHHmmss") + " +0100"
    : t.UtcDateTime.ToString("yyyyMMddHHmmss") + " +0000";

static string Esc(string s) => SecurityElement.Escape(s) ?? "";

static byte[] Gzip(byte[] bytes)
{
    using var output = new MemoryStream();
    using (var zip = new GZipStream(output, CompressionLevel.Fastest)) zip.Write(bytes);
    return output.ToArray();
}

string? Option(string name)
{
    var i = Array.IndexOf(args, name);
    return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
}

/// <param name="ListName">The name in get_live_streams.</param>
/// <param name="EpgId">epg_channel_id in get_live_streams ("" or null when the panel leaves it empty).</param>
/// <param name="XmltvId">The channel's id in xmltv.php (null: not in the guide file).</param>
/// <param name="XmltvName">The channel's display-name in xmltv.php.</param>
/// <param name="InApi">Whether get_short_epg and get_simple_data_table know the channel.</param>
record GuideInfo(string ListName, string? EpgId, string? XmltvId, string? XmltvName, bool InApi);
