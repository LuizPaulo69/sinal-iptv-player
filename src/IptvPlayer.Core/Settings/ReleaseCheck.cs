using System.Net.Http.Headers;
using System.Text.Json;

namespace IptvPlayer.Core.Settings;

/// <summary>The newest published version: its number and the page to download it from.</summary>
public sealed record ReleaseInfo(Version Version, string PageUrl);

/// <summary>
/// Asks GitHub which version is the newest. Only the version number and the page address come back;
/// nothing about the user, the account or the channels is sent.
/// </summary>
public static class ReleaseCheck
{
    public const string ProjectUrl = "https://github.com/LuizPaulo69/sinal-iptv-player";
    public const string LatestReleaseApi = "https://api.github.com/repos/LuizPaulo69/sinal-iptv-player/releases/latest";

    /// <summary>The newest release, or null when the answer has none (no release yet, or a draft).</summary>
    /// <exception cref="HttpRequestException">No answer, or GitHub refused (too many requests, for example).</exception>
    public static async Task<ReleaseInfo?> GetLatestAsync(HttpClient http, string apiUrl, string appVersion, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, apiUrl);
        // GitHub refuses requests without a User-Agent.
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("SinalIPTVPlayer", appVersion));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        using var response = await http.SendAsync(request, ct);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return null; // no release published yet
        response.EnsureSuccessStatusCode();
        await using var body = await response.Content.ReadAsStreamAsync(ct);
        return Parse(await JsonDocument.ParseAsync(body, cancellationToken: ct));
    }

    /// <summary>Reads GitHub's answer for releases/latest.</summary>
    public static ReleaseInfo? Parse(JsonDocument doc)
    {
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) return null;
        if (Bool(root, "draft") || Bool(root, "prerelease")) return null;
        var version = UpdateVersion.Parse(Text(root, "tag_name")) ?? UpdateVersion.Parse(Text(root, "name"));
        if (version is null) return null;
        var page = Text(root, "html_url");
        // Only a page of this project is opened in the browser.
        if (page is null || !page.StartsWith(ProjectUrl + "/", StringComparison.OrdinalIgnoreCase))
            page = ProjectUrl + "/releases/latest";
        return new ReleaseInfo(version, page);
    }

    private static string? Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static bool Bool(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
}
