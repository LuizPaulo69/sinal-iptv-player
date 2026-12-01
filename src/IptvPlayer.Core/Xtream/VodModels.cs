namespace IptvPlayer.Core.Xtream;

public sealed record VodCategory(string Id, string Name);

/// <summary>What movies and series have in common for lists, categories and search.</summary>
public interface IVodItem
{
    long Id { get; }
    string Name { get; }
    string CategoryId { get; }
    IReadOnlyList<string> ExtraCategoryIds { get; }
    string? PosterUrl { get; }
}

/// <summary>A movie in the provider's list (get_vod_streams).</summary>
public sealed record Movie(
    long StreamId,
    string Name,
    string CategoryId,
    string? PosterUrl,
    double? Rating,
    string? Extension,
    int? Year,
    DateTimeOffset? Added) : IVodItem
{
    public IReadOnlyList<string> ExtraCategoryIds { get; init; } = [];
    long IVodItem.Id => StreamId;
}

/// <summary>What get_vod_info adds about one movie. Every field may be missing.</summary>
public sealed record MovieDetails(
    string? Plot,
    string? Genre,
    string? Director,
    string? Cast,
    string? ReleaseDate,
    int? DurationSeconds,
    string? PosterUrl,
    string? BackdropUrl,
    string? TrailerUrl,
    string? Country,
    double? Rating,
    string? Extension,
    string? OriginalName);

/// <summary>A series in the provider's list (get_series).</summary>
public sealed record Series(
    long SeriesId,
    string Name,
    string CategoryId,
    string? PosterUrl,
    double? Rating,
    int? Year,
    string? Plot,
    string? Genre,
    DateTimeOffset? Updated) : IVodItem
{
    public IReadOnlyList<string> ExtraCategoryIds { get; init; } = [];
    long IVodItem.Id => SeriesId;
}

/// <summary>What get_series_info says about one series: its details and its episodes, by season.</summary>
public sealed record SeriesDetails(
    string? Plot,
    string? Genre,
    string? Director,
    string? Cast,
    string? ReleaseDate,
    string? PosterUrl,
    string? BackdropUrl,
    string? TrailerUrl,
    double? Rating,
    IReadOnlyList<Season> Seasons);

public sealed record Season(int Number, string Name, string? CoverUrl, IReadOnlyList<Episode> Episodes);

public sealed record Episode(
    long Id,
    int Season,
    int Number,
    string Title,
    string Extension,
    string? Plot,
    int? DurationSeconds,
    string? ImageUrl,
    string? ReleaseDate);
