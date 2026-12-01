using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace IptvPlayer.Core.Xtream;

/// <summary>
/// Reads the movie and series answers of the panel. Panels differ a lot here (the extension in
/// movie_data or in info, episodes grouped by season or in one list, info sent as [] when empty,
/// numbers as text), so every field is optional and read loosely.
/// </summary>
internal static partial class VodParser
{
    public static List<VodCategory> Categories(JsonDocument? doc)
    {
        var list = new List<VodCategory>();
        if (doc is null || doc.RootElement.ValueKind != JsonValueKind.Array) return list;
        foreach (var item in doc.RootElement.EnumerateArray())
        {
            if (JsonRead.Text(item, "category_id") is not { } id) continue;
            list.Add(new VodCategory(id, JsonRead.Text(item, "category_name") ?? "Sem nome"));
        }
        return list;
    }

    public static List<Movie> Movies(JsonDocument? doc, string? onlyCategory)
    {
        var list = new List<Movie>();
        if (doc is null || doc.RootElement.ValueKind != JsonValueKind.Array) return list;
        foreach (var item in doc.RootElement.EnumerateArray())
        {
            if (JsonRead.Long(item, "stream_id") is not { } id) continue;
            if (!Placement(item, onlyCategory, out var primary, out var extra)) continue;
            var name = JsonRead.Text(item, "name") ?? $"Filme {id}";
            list.Add(new Movie(
                StreamId: id,
                Name: name,
                CategoryId: primary,
                PosterUrl: JsonRead.Text(item, "stream_icon") ?? JsonRead.Text(item, "cover"),
                Rating: Rating(item),
                Extension: CleanExtension(JsonRead.Text(item, "container_extension")),
                Year: Year(JsonRead.Text(item, "year") ?? JsonRead.Text(item, "releaseDate") ?? JsonRead.Text(item, "release_date"), name),
                Added: Unix(JsonRead.Long(item, "added")))
            {
                ExtraCategoryIds = extra,
            });
        }
        return list;
    }

    public static List<Series> SeriesList(JsonDocument? doc, string? onlyCategory)
    {
        var list = new List<Series>();
        if (doc is null || doc.RootElement.ValueKind != JsonValueKind.Array) return list;
        foreach (var item in doc.RootElement.EnumerateArray())
        {
            if (JsonRead.Long(item, "series_id") is not { } id) continue;
            if (!Placement(item, onlyCategory, out var primary, out var extra)) continue;
            var name = JsonRead.Text(item, "name") ?? $"Série {id}";
            list.Add(new Series(
                SeriesId: id,
                Name: name,
                CategoryId: primary,
                PosterUrl: JsonRead.Text(item, "cover") ?? JsonRead.Text(item, "stream_icon"),
                Rating: Rating(item),
                Year: Year(JsonRead.Text(item, "year") ?? JsonRead.Text(item, "releaseDate") ?? JsonRead.Text(item, "release_date"), name),
                Plot: JsonRead.Text(item, "plot"),
                Genre: JsonRead.Text(item, "genre"),
                Updated: Unix(JsonRead.Long(item, "last_modified")))
            {
                ExtraCategoryIds = extra,
            });
        }
        return list;
    }

    public static MovieDetails? MovieInfo(JsonDocument? doc)
    {
        if (doc is null || doc.RootElement.ValueKind != JsonValueKind.Object) return null;
        var root = doc.RootElement;
        var info = Child(root, "info");
        var data = Child(root, "movie_data");
        return new MovieDetails(
            Plot: JsonRead.Text(info, "plot") ?? JsonRead.Text(info, "description"),
            Genre: JsonRead.Text(info, "genre"),
            Director: JsonRead.Text(info, "director"),
            Cast: JsonRead.Text(info, "cast") ?? JsonRead.Text(info, "actors"),
            ReleaseDate: ReleaseDate(info),
            DurationSeconds: Duration(info),
            PosterUrl: JsonRead.Text(info, "movie_image") ?? JsonRead.Text(info, "cover_big") ?? JsonRead.Text(info, "cover"),
            BackdropUrl: Backdrop(info),
            TrailerUrl: Trailer(JsonRead.Text(info, "youtube_trailer") ?? JsonRead.Text(info, "trailer")),
            Country: JsonRead.Text(info, "country"),
            Rating: Rating(info),
            Extension: CleanExtension(JsonRead.Text(data, "container_extension") ?? JsonRead.Text(info, "container_extension")),
            OriginalName: JsonRead.Text(info, "o_name") ?? JsonRead.Text(info, "original_name"));
    }

    public static SeriesDetails? SeriesInfo(JsonDocument? doc, string? seriesName = null)
    {
        if (doc is null || doc.RootElement.ValueKind != JsonValueKind.Object) return null;
        var root = doc.RootElement;
        var info = Child(root, "info");

        // Season names and covers, when the panel sends them.
        var meta = new Dictionary<int, (string? Name, string? Cover)>();
        if (root.TryGetProperty("seasons", out var seasons) && seasons.ValueKind == JsonValueKind.Array)
        {
            foreach (var s in seasons.EnumerateArray())
            {
                if (JsonRead.Int(s, "season_number") is not { } n) continue;
                meta[n] = (JsonRead.Text(s, "name"), JsonRead.Text(s, "cover_big") ?? JsonRead.Text(s, "cover"));
            }
        }

        var episodes = new List<Episode>();
        if (root.TryGetProperty("episodes", out var all))
        {
            if (all.ValueKind == JsonValueKind.Object)
            {
                foreach (var season in all.EnumerateObject())
                {
                    int.TryParse(season.Name, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number);
                    ReadEpisodes(season.Value, number, episodes, seriesName);
                }
            }
            else if (all.ValueKind == JsonValueKind.Array)
            {
                var index = 0;
                foreach (var entry in all.EnumerateArray())
                {
                    index++;
                    if (entry.ValueKind == JsonValueKind.Array) ReadEpisodes(entry, index, episodes, seriesName); // one array per season
                    else ReadEpisode(entry, 0, 0, episodes, seriesName);                                         // one flat list
                }
            }
        }

        var grouped = episodes
            .GroupBy(e => e.Season)
            .OrderBy(g => g.Key)
            .Select(g =>
            {
                meta.TryGetValue(g.Key, out var m);
                var name = string.IsNullOrWhiteSpace(m.Name) || int.TryParse(m.Name, out _) ? $"Temporada {g.Key}" : m.Name!;
                var list = g.OrderBy(e => e.Number).ThenBy(e => e.Id).ToList();
                return new Season(g.Key, name, m.Cover, list);
            })
            .ToList();

        return new SeriesDetails(
            Plot: JsonRead.Text(info, "plot") ?? JsonRead.Text(info, "description"),
            Genre: JsonRead.Text(info, "genre"),
            Director: JsonRead.Text(info, "director"),
            Cast: JsonRead.Text(info, "cast") ?? JsonRead.Text(info, "actors"),
            ReleaseDate: ReleaseDate(info),
            PosterUrl: JsonRead.Text(info, "cover") ?? JsonRead.Text(info, "cover_big"),
            BackdropUrl: Backdrop(info),
            TrailerUrl: Trailer(JsonRead.Text(info, "youtube_trailer") ?? JsonRead.Text(info, "trailer")),
            Rating: Rating(info),
            Seasons: grouped);
    }

    private static void ReadEpisodes(JsonElement array, int season, List<Episode> into, string? seriesName)
    {
        if (array.ValueKind != JsonValueKind.Array) return;
        var index = 0;
        foreach (var e in array.EnumerateArray()) ReadEpisode(e, season, ++index, into, seriesName);
    }

    private static void ReadEpisode(JsonElement e, int season, int position, List<Episode> into, string? seriesName)
    {
        if (e.ValueKind != JsonValueKind.Object || JsonRead.Long(e, "id") is not { } id) return;
        var info = Child(e, "info");
        var s = JsonRead.Int(e, "season") ?? (season > 0 ? season : 1);
        var number = JsonRead.Int(e, "episode_num") ?? (position > 0 ? position : 1);
        into.Add(new Episode(
            Id: id,
            Season: s,
            Number: number,
            Title: EpisodeTitle(JsonRead.Text(e, "title") ?? JsonRead.Text(info, "name"), seriesName, number),
            Extension: CleanExtension(JsonRead.Text(e, "container_extension")) ?? "mp4",
            Plot: JsonRead.Text(info, "plot") ?? JsonRead.Text(info, "description"),
            DurationSeconds: Duration(info),
            ImageUrl: JsonRead.Text(info, "movie_image") ?? JsonRead.Text(info, "cover_big"),
            ReleaseDate: ReleaseDate(info)));
    }

    /// <summary>
    /// Panels often name episodes "Nome da Série - S01E03 - Título". The series name and the code are
    /// already on screen, so only the title is kept; with no title left, "Episódio 3".
    /// </summary>
    internal static string EpisodeTitle(string? raw, string? seriesName, int number)
    {
        var title = raw?.Trim() ?? "";
        var code = EpisodeCode().Match(title);
        if (code.Success) title = title[(code.Index + code.Length)..].Trim(' ', '-', '–', ':', '.');
        else if (seriesName is not null && title.StartsWith(seriesName, StringComparison.OrdinalIgnoreCase))
            title = title[seriesName.Length..].Trim(' ', '-', '–', ':', '.');
        return title.Length == 0 ? $"Episódio {number}" : title;
    }

    [GeneratedRegex(@"\bS\d{1,2}\s*E\d{1,3}\b", RegexOptions.IgnoreCase)]
    private static partial Regex EpisodeCode();

    /// <summary>The category the item is shown under, and the others it is also listed in.</summary>
    private static bool Placement(JsonElement item, string? onlyCategory, out string primary, out IReadOnlyList<string> extra)
    {
        var cat = JsonRead.Text(item, "category_id");
        var cats = JsonRead.StrArray(item, "category_ids");
        primary = cat ?? onlyCategory ?? (cats.Count > 0 ? cats[0] : "");
        var first = primary;
        extra = cats.Where(c => c != first).Distinct().ToList();
        if (onlyCategory is null) return true;
        return cat == onlyCategory || cats.Contains(onlyCategory) || (cat is null && cats.Count == 0);
    }

    /// <summary>An object property; panels send [] instead of {} when there is nothing.</summary>
    private static JsonElement Child(JsonElement obj, string name) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Object ? v : default;

    /// <summary>0 to 10. Some panels send only the 0-5 scale.</summary>
    private static double? Rating(JsonElement item)
    {
        if (JsonRead.Double(item, "rating") is { } r and > 0 and <= 10) return Math.Round(r, 1);
        if (JsonRead.Double(item, "rating_5based") is { } r5 and > 0 and <= 5) return Math.Round(r5 * 2, 1);
        return null;
    }

    private static string? ReleaseDate(JsonElement info) =>
        JsonRead.Text(info, "releasedate") ?? JsonRead.Text(info, "release_date") ?? JsonRead.Text(info, "releaseDate");

    private static int? Duration(JsonElement info)
    {
        if (JsonRead.Int(info, "duration_secs") is { } secs and > 0) return secs;
        return ParseDuration(JsonRead.Text(info, "duration"));
    }

    /// <summary>"01:52:00" or "52:00" in seconds.</summary>
    internal static int? ParseDuration(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var parts = text.Trim().Split(':');
        if (parts.Length is < 2 or > 3) return null;
        var total = 0;
        foreach (var part in parts)
        {
            if (!int.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) || n < 0) return null;
            total = total * 60 + n;
        }
        return total > 0 ? total : null;
    }

    private static string? Backdrop(JsonElement info)
    {
        var list = JsonRead.StrArray(info, "backdrop_path");
        return list.Count > 0 ? list[0] : JsonRead.Text(info, "backdrop_path");
    }

    /// <summary>A YouTube link from what the panel sends: a full address or just the video id.</summary>
    internal static string? Trailer(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var v = value.Trim();
        if (v.Contains("youtube.com/", StringComparison.OrdinalIgnoreCase) || v.Contains("youtu.be/", StringComparison.OrdinalIgnoreCase))
            return v.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? v : "https://" + v.TrimStart('/');
        return YoutubeId().IsMatch(v) ? "https://www.youtube.com/watch?v=" + v : null;
    }

    [GeneratedRegex("^[A-Za-z0-9_-]{11}$")]
    private static partial Regex YoutubeId();

    /// <summary>The year from a release date ("2021-05-03"), or from the name ("Filme (2021)").</summary>
    internal static int? Year(string? releaseDate, string? name)
    {
        foreach (var text in new[] { releaseDate, name })
        {
            if (string.IsNullOrWhiteSpace(text)) continue;
            var match = YearPattern().Match(text);
            if (match.Success) return int.Parse(match.Value, CultureInfo.InvariantCulture);
        }
        return null;
    }

    [GeneratedRegex(@"\b(19[2-9]\d|20[0-4]\d)\b")]
    private static partial Regex YearPattern();

    private static string? CleanExtension(string? ext)
    {
        var e = ext?.Trim().TrimStart('.').ToLowerInvariant();
        return string.IsNullOrEmpty(e) || e.Length > 5 || !e.All(char.IsAsciiLetterOrDigit) ? null : e;
    }

    private static DateTimeOffset? Unix(long? seconds)
    {
        if (seconds is not > 0) return null;
        try { return DateTimeOffset.FromUnixTimeSeconds(seconds.Value); }
        catch (ArgumentOutOfRangeException) { return null; }
    }
}
