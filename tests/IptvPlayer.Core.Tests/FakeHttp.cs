using System.Net;
using System.Text;

namespace IptvPlayer.Core.Tests;

/// <summary>Answers HTTP requests from a lambda, and records the URLs it was asked for.</summary>
internal sealed class FakeHttp(Func<Uri, HttpResponseMessage> respond) : HttpMessageHandler
{
    public List<Uri> Requests { get; } = [];

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Requests.Add(request.RequestUri!);
        return Task.FromResult(respond(request.RequestUri!));
    }

    public static HttpResponseMessage Json(string body, HttpStatusCode code = HttpStatusCode.OK) =>
        new(code) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    public static HttpResponseMessage Status(HttpStatusCode code, string body = "") =>
        new(code) { Content = new StringContent(body) };

    public static HttpClient Client(Func<Uri, HttpResponseMessage> respond, out FakeHttp handler)
    {
        handler = new FakeHttp(respond);
        return new HttpClient(handler);
    }
}

/// <summary>Throws from SendAsync, to simulate network failures.</summary>
internal sealed class ThrowingHttp(Exception error) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
        Task.FromException<HttpResponseMessage>(error);
}
