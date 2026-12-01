using System.Text.RegularExpressions;
using IptvPlayer.Core.Xtream;

namespace IptvPlayer.Core;

/// <summary>Keeps the Xtream username and password out of log files.</summary>
public static partial class Secrets
{
    [GeneratedRegex(@"(?<key>username|password)=[^&\s""']*", RegexOptions.IgnoreCase)]
    private static partial Regex QueryCredentials();

    // /live/USER/PASS/123.ts, /movie/USER/PASS/…, /series/…, /timeshift/…
    [GeneratedRegex(@"/(?<kind>live|movie|series|timeshift)/[^/\s""']+/[^/\s""']+/", RegexOptions.IgnoreCase)]
    private static partial Regex PathCredentials();

    public static string Redact(string text, XtreamAccount? account = null)
    {
        if (string.IsNullOrEmpty(text)) return text;

        var result = QueryCredentials().Replace(text, m => m.Groups["key"].Value + "=***");
        result = PathCredentials().Replace(result, m => $"/{m.Groups["kind"].Value}/***/***/");

        // Also catch the password where it shows up outside a URL. Very short values are skipped
        // so a one-letter password does not blank out every matching letter of the log.
        if (account is { Password.Length: >= 4 })
        {
            result = result.Replace(account.Password, "***", StringComparison.Ordinal);
            var escaped = Uri.EscapeDataString(account.Password);
            if (escaped != account.Password) result = result.Replace(escaped, "***", StringComparison.Ordinal);
        }
        return result;
    }
}
