using System.Web;

namespace IptvPlayer.Core.Xtream;

/// <summary>What the user typed in the "Servidor" field, cleaned up.</summary>
/// <param name="BaseUrl">Scheme, host, port and optional sub-path, without a trailing slash.</param>
/// <param name="Username">Filled when the user pasted an M3U/API link that carries it.</param>
/// <param name="Password">Filled when the user pasted an M3U/API link that carries it.</param>
public sealed record ServerInput(string BaseUrl, string? Username, string? Password);

public static class ServerAddress
{
    // Files that providers put at the end of the links they send out.
    private static readonly string[] KnownFiles = ["player_api.php", "get.php", "xmltv.php", "panel_api.php"];

    /// <summary>
    /// Accepts "host:port", "http://host:port/", an API link or the M3U link a provider sends
    /// (get.php?username=…&amp;password=…) and returns the base URL the Xtream API lives under.
    /// </summary>
    public static bool TryParse(string? input, out ServerInput result, out string? error)
    {
        result = new ServerInput("", null, null);
        error = null;

        var text = input?.Trim() ?? "";
        if (text.Length == 0)
        {
            error = "Informe o endereço do servidor.";
            return false;
        }

        if (!text.Contains("://", StringComparison.Ordinal))
            text = "http://" + text;

        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            || string.IsNullOrEmpty(uri.Host))
        {
            error = "Endereço inválido. Exemplo: http://servidor.com:8080";
            return false;
        }

        var query = HttpUtility.ParseQueryString(uri.Query);
        var username = NullIfEmpty(query["username"]);
        var password = NullIfEmpty(query["password"]);

        var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries).ToList();
        if (segments.Count > 0 && KnownFiles.Contains(segments[^1], StringComparer.OrdinalIgnoreCase))
            segments.RemoveAt(segments.Count - 1);

        var path = segments.Count == 0 ? "" : "/" + string.Join('/', segments);
        result = new ServerInput($"{uri.Scheme}://{uri.Authority}{path}", username, password);
        return true;
    }

    private static string? NullIfEmpty(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
