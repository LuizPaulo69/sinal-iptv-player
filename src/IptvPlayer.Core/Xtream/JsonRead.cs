using System.Globalization;
using System.Text.Json;

namespace IptvPlayer.Core.Xtream;

/// <summary>
/// Xtream panels are loose with types: the same field comes as a number on one server,
/// as a string on another, and as "" or null when empty. These readers accept all of it.
/// </summary>
internal static class JsonRead
{
    public static string? Str(JsonElement obj, string name)
    {
        if (!TryGet(obj, name, out var v)) return null;
        return v.ValueKind switch
        {
            JsonValueKind.String => v.GetString(),
            JsonValueKind.Number => v.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => null,
        };
    }

    /// <summary>Like <see cref="Str"/>, but blank strings become null.</summary>
    public static string? Text(JsonElement obj, string name)
    {
        var s = Str(obj, name)?.Trim();
        return string.IsNullOrEmpty(s) ? null : s;
    }

    public static long? Long(JsonElement obj, string name)
    {
        if (!TryGet(obj, name, out var v)) return null;
        switch (v.ValueKind)
        {
            case JsonValueKind.Number:
                if (v.TryGetInt64(out var l)) return l;
                return v.TryGetDouble(out var d) && !double.IsNaN(d) ? (long)d : null;
            case JsonValueKind.String:
                var s = v.GetString()?.Trim();
                if (long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var ls)) return ls;
                return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var ds) ? (long)ds : null;
            case JsonValueKind.True:
                return 1;
            case JsonValueKind.False:
                return 0;
            default:
                return null;
        }
    }

    public static int? Int(JsonElement obj, string name) =>
        Long(obj, name) is { } l and >= int.MinValue and <= int.MaxValue ? (int)l : null;

    /// <summary>A number sent as a number or as text ("7.3" or "7,3").</summary>
    public static double? Double(JsonElement obj, string name)
    {
        if (!TryGet(obj, name, out var v)) return null;
        switch (v.ValueKind)
        {
            case JsonValueKind.Number:
                return v.TryGetDouble(out var d) && double.IsFinite(d) ? d : null;
            case JsonValueKind.String:
                var s = v.GetString()?.Trim().Replace(',', '.');
                return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var ds) && double.IsFinite(ds) ? ds : null;
            default:
                return null;
        }
    }

    public static IReadOnlyList<string> StrArray(JsonElement obj, string name)
    {
        if (!TryGet(obj, name, out var v) || v.ValueKind != JsonValueKind.Array) return [];
        var list = new List<string>();
        foreach (var item in v.EnumerateArray())
        {
            var s = item.ValueKind switch
            {
                JsonValueKind.String => item.GetString(),
                JsonValueKind.Number => item.GetRawText(),
                _ => null,
            };
            if (!string.IsNullOrWhiteSpace(s)) list.Add(s.Trim());
        }
        return list;
    }

    private static bool TryGet(JsonElement obj, string name, out JsonElement value)
    {
        value = default;
        return obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out value);
    }
}
