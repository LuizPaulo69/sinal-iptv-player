using System.Net;
using IptvPlayer.Core.Xtream;

namespace IptvPlayer.Core.Tests;

public class XtreamClientTests
{
    private static readonly XtreamAccount Account = new("http://srv.test:8080", "joao", "se nha/1");

    private static XtreamClient Client(Func<Uri, HttpResponseMessage> respond, out FakeHttp handler) =>
        new(FakeHttp.Client(respond, out handler), Account);

    [Fact]
    public async Task Login_reads_account_info_with_loose_types()
    {
        const string body = """
        {
          "user_info": {
            "username": "joao", "auth": 1, "status": "Active",
            "exp_date": "1893456000", "is_trial": "0",
            "active_cons": "0", "max_connections": "2",
            "allowed_output_formats": ["m3u8", "ts", "rtmp"]
          },
          "server_info": { "url": "srv.test", "port": "8080" }
        }
        """;
        var client = Client(_ => FakeHttp.Json(body), out var http);

        var info = await client.LoginAsync();

        Assert.True(info.IsActive);
        Assert.False(info.IsTrial);
        Assert.Equal(2, info.MaxConnections);
        Assert.Equal(0, info.ActiveConnections);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1893456000), info.ExpiresAt);
        Assert.Equal(["m3u8", "ts", "rtmp"], info.AllowedOutputFormats);

        var url = http.Requests.Single().AbsoluteUri;
        Assert.StartsWith("http://srv.test:8080/player_api.php?username=joao&password=se%20nha%2F1", url);
        Assert.DoesNotContain("action=", url);
    }

    [Fact]
    public async Task Login_accepts_null_expiry_and_string_auth()
    {
        var client = Client(_ => FakeHttp.Json("""{"user_info":{"auth":"1","status":"Active","exp_date":null}}"""), out _);

        var info = await client.LoginAsync();

        Assert.Null(info.ExpiresAt);
        Assert.Null(info.MaxConnections);
        Assert.Empty(info.AllowedOutputFormats);
    }

    [Theory]
    [InlineData("""{"user_info":{"auth":0}}""", XtreamErrorKind.InvalidCredentials)]
    [InlineData("", XtreamErrorKind.InvalidCredentials)]
    [InlineData("<html><body>nginx</body></html>", XtreamErrorKind.NotXtream)]
    [InlineData("""{"ok":true}""", XtreamErrorKind.NotXtream)]
    [InlineData("[]", XtreamErrorKind.NotXtream)]
    public async Task Login_failures_are_classified(string body, XtreamErrorKind kind)
    {
        var client = Client(_ => FakeHttp.Json(body), out _);

        var e = await Assert.ThrowsAsync<XtreamException>(() => client.LoginAsync());

        Assert.Equal(kind, e.Kind);
        Assert.False(string.IsNullOrWhiteSpace(e.Message));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, XtreamErrorKind.InvalidCredentials)]
    [InlineData(HttpStatusCode.Forbidden, XtreamErrorKind.AccessDenied)]
    [InlineData(HttpStatusCode.BadGateway, XtreamErrorKind.ServerError)]
    public async Task Http_errors_are_classified(HttpStatusCode code, XtreamErrorKind kind)
    {
        var client = Client(_ => FakeHttp.Status(code), out _);

        var e = await Assert.ThrowsAsync<XtreamException>(() => client.LoginAsync());

        Assert.Equal(kind, e.Kind);
    }

    [Fact]
    public async Task Network_failure_becomes_a_friendly_error()
    {
        var client = new XtreamClient(new HttpClient(new ThrowingHttp(new HttpRequestException("refused"))), Account);

        var e = await Assert.ThrowsAsync<XtreamException>(() => client.LoginAsync());

        Assert.Equal(XtreamErrorKind.Network, e.Kind);
    }

    [Fact]
    public async Task Timeout_becomes_a_friendly_error()
    {
        var client = new XtreamClient(new HttpClient(new ThrowingHttp(new TaskCanceledException("timeout"))), Account);

        var e = await Assert.ThrowsAsync<XtreamException>(() => client.LoginAsync());

        Assert.Equal(XtreamErrorKind.Timeout, e.Kind);
    }

    [Fact]
    public async Task Cancellation_by_the_caller_is_not_reported_as_timeout()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var client = new XtreamClient(new HttpClient(new ThrowingHttp(new TaskCanceledException())), Account);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.LoginAsync(cts.Token));
    }

    [Fact]
    public async Task Categories_accept_numeric_ids_and_skip_broken_items()
    {
        const string body = """
        [
          {"category_id":"1","category_name":"Abertos","parent_id":0},
          {"category_id":2,"category_name":"Esportes"},
          {"category_name":"sem id"},
          {"category_id":"3","category_name":""}
        ]
        """;
        var client = Client(_ => FakeHttp.Json(body), out var http);

        var cats = await client.GetLiveCategoriesAsync();

        Assert.Equal([new LiveCategory("1", "Abertos"), new LiveCategory("2", "Esportes"), new LiveCategory("3", "Sem nome")], cats);
        Assert.EndsWith("&action=get_live_categories", http.Requests.Single().AbsoluteUri);
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("[]")]
    public async Task Empty_lists_come_back_empty(string body)
    {
        var client = Client(_ => FakeHttp.Json(body), out _);

        Assert.Empty(await client.GetLiveCategoriesAsync());
        Assert.Empty(await client.GetLiveStreamsAsync("1"));
    }

    [Fact]
    public async Task Streams_are_parsed_and_filtered_by_category()
    {
        const string body = """
        [
          {"num":1,"name":" Canal Um HD ","stream_type":"live","stream_id":101,"stream_icon":"http://img/1.png",
           "epg_channel_id":"um.br","category_id":"7","tv_archive":1},
          {"num":"2","name":"Canal Dois","stream_id":"102","stream_icon":"","epg_channel_id":null,"category_id":7,"tv_archive":"0"},
          {"num":3,"name":"De outra categoria","stream_id":103,"category_id":"8"},
          {"num":4,"name":"Várias categorias","stream_id":104,"category_id":"8","category_ids":[8,7]},
          {"num":5,"name":"Sem id"},
          {"num":6,"stream_id":106,"category_id":"7"}
        ]
        """;
        var client = Client(_ => FakeHttp.Json(body), out var http);

        var list = await client.GetLiveStreamsAsync("7");

        Assert.Equal([101L, 102L, 104L, 106L], list.Select(c => c.StreamId));
        var first = list[0];
        Assert.Equal("Canal Um HD", first.Name);
        Assert.Equal(1, first.Number);
        Assert.Equal("http://img/1.png", first.LogoUrl);
        Assert.Equal("um.br", first.EpgChannelId);
        Assert.True(first.HasArchive);
        Assert.Null(list[1].LogoUrl);
        Assert.False(list[1].HasArchive);
        Assert.Equal("Canal 106", list[3].Name);
        Assert.EndsWith("&action=get_live_streams&category_id=7", http.Requests.Single().AbsoluteUri);
    }

    [Fact]
    public void Live_url_escapes_credentials()
    {
        var client = new XtreamClient(new HttpClient(), Account);
        var channel = new LiveChannel(101, "Um", 1, "7", null, null, false);

        Assert.Equal("http://srv.test:8080/live/joao/se%20nha%2F1/101.ts", client.LiveStreamUrl(channel, "ts"));
    }

    [Theory]
    [InlineData(new string[0], "ts")]
    [InlineData(new[] { "m3u8", "ts" }, "ts")]
    [InlineData(new[] { "m3u8" }, "m3u8")]
    [InlineData(new[] { "M3U8", "rtmp" }, "m3u8")]
    [InlineData(new[] { "rtmp" }, "ts")]
    public void Picks_ts_unless_only_hls_is_allowed(string[] formats, string expected)
    {
        var info = new AccountInfo("Active", null, false, 1, 0, formats);

        Assert.Equal(expected, XtreamClient.PickLiveExtension(info));
    }
}
