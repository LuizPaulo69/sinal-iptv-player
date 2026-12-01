using System.Globalization;
using System.Text.RegularExpressions;

namespace IptvPlayer.Core;

/// <summary>
/// VLC only says "error" when a stream does not open; the reason is in its log lines.
/// These read the reason so the app can say what happened and decide whether to retry.
/// </summary>
public static partial class VlcLog
{
    /// <summary>Cause code used when the stream's server could not be reached at all.</summary>
    public const string NoConnection = "sem-conexao";

    // "HTTP 404 error" (access module) and "error: HTTP/1.1 404 Not Found" (http module).
    [GeneratedRegex(@"\bHTTP(?:/\d\.\d)?\s+(?<code>[1-5]\d\d)\b")]
    private static partial Regex HttpStatus();

    /// <summary>The HTTP error status (400-599) a line reports, or null.</summary>
    public static int? HttpError(string? message)
    {
        if (string.IsNullOrEmpty(message)) return null;
        var match = HttpStatus().Match(message);
        if (!match.Success) return null;
        var code = int.Parse(match.Groups["code"].Value, CultureInfo.InvariantCulture);
        return code >= 400 ? code : null;
    }

    /// <summary>True for lines saying the server could not be reached (refused, unreachable, unknown name).</summary>
    public static bool IsConnectionFailure(string? message) =>
        !string.IsNullOrEmpty(message)
        && (message.Contains("cannot connect", StringComparison.OrdinalIgnoreCase)
            || message.Contains("connection failure", StringComparison.OrdinalIgnoreCase)
            || message.Contains("cannot resolve", StringComparison.OrdinalIgnoreCase));
}
