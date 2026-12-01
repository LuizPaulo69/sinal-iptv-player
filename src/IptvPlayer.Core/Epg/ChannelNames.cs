using IptvPlayer.Core.Library;

namespace IptvPlayer.Core.Epg;

/// <summary>
/// Matches a list channel to a guide channel by name, for panels that leave epg_channel_id empty:
/// "BR: Canal Teste FHD" and "Canal Teste" both become "canal teste".
/// </summary>
public static class ChannelNames
{
    private static readonly HashSet<string> Quality = new(StringComparer.Ordinal)
    {
        "hd", "fhd", "uhd", "sd", "hq", "4k", "8k", "h264", "h265", "hevc",
        "720p", "1080p", "1080i", "2160p", "50fps", "60fps", "alt", "backup", "bkp",
    };

    private static readonly HashSet<string> CountryPrefix = new(StringComparer.Ordinal)
    {
        "br", "bra", "pt", "us", "usa", "uk", "es", "ar", "mx", "fr", "it", "de",
    };

    /// <summary>What identifies the channel, without quality tags or a country prefix. Null when nothing is left.</summary>
    public static string? Key(string? name)
    {
        var tokens = TextSearch.Normalize(name).Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        if (tokens.Count > 1 && CountryPrefix.Contains(tokens[0])) tokens.RemoveAt(0);
        tokens.RemoveAll(Quality.Contains);
        return tokens.Count == 0 ? null : string.Join(' ', tokens);
    }
}
