using System.Globalization;
using System.Text;
using System.Text.Json;
using IptvPlayer.Core.Epg;

namespace IptvPlayer.Core.Xtream;

/// <summary>
/// Reads the panel's per-channel guide (get_short_epg and get_simple_data_table): an "epg_listings"
/// array whose titles and descriptions come in base64, with Unix timestamps for start and stop.
/// </summary>
internal static class EpgListings
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <param name="serverOffset">The panel's UTC offset, for listings that only carry "start"/"end" as text.</param>
    public static List<Programme> Parse(JsonDocument? doc, TimeSpan? serverOffset)
    {
        var result = new List<Programme>();
        if (doc is null) return result;

        var root = doc.RootElement;
        JsonElement listings;
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("epg_listings", out var inner)
            && inner.ValueKind == JsonValueKind.Array)
        {
            listings = inner;
        }
        else if (root.ValueKind == JsonValueKind.Array)
        {
            listings = root;
        }
        else
        {
            return result;
        }

        foreach (var item in listings.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            var start = Time(item, "start_timestamp", "start", serverOffset);
            var stop = Time(item, "stop_timestamp", "end", serverOffset) ?? Time(item, null, "stop", serverOffset);
            if (start is null || stop is null || stop <= start) continue;

            result.Add(new Programme(start.Value, stop.Value, Decode(JsonRead.Text(item, "title")) ?? "Sem título")
            {
                Description = Decode(JsonRead.Text(item, "description")) ?? "",
            });
        }

        result.Sort(static (a, b) => a.Start.CompareTo(b.Start));
        for (var i = result.Count - 1; i > 0; i--)
        {
            if (result[i].Start == result[i - 1].Start) result.RemoveAt(i);
            else if (result[i].Start < result[i - 1].Stop) result[i - 1] = result[i - 1] with { Stop = result[i].Start };
        }
        return result;
    }

    /// <summary>Base64 text as the panel sends it; plain text is kept as it is.</summary>
    internal static string? Decode(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        try
        {
            var text = StrictUtf8.GetString(Convert.FromBase64String(value)).Trim();
            return text.Length == 0 ? null : text;
        }
        catch (FormatException)
        {
            return value.Trim();
        }
        catch (DecoderFallbackException)
        {
            return value.Trim();
        }
    }

    private static DateTimeOffset? Time(JsonElement item, string? timestampField, string textField, TimeSpan? serverOffset)
    {
        if (timestampField is not null && JsonRead.Long(item, timestampField) is { } ts and > 0 and < 32503680000)
            return DateTimeOffset.FromUnixTimeSeconds(ts);

        var text = JsonRead.Text(item, textField);
        if (text is null || !DateTime.TryParseExact(text, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var local))
        {
            return null;
        }
        var offset = serverOffset ?? TimeZoneInfo.Local.GetUtcOffset(local);
        return new DateTimeOffset(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), offset);
    }
}
