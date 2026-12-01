namespace IptvPlayer.Core.Xtream;

/// <summary>Login data. <see cref="Server"/> is already normalized by <see cref="ServerAddress"/>.</summary>
public sealed record XtreamAccount(string Server, string Username, string Password);

/// <summary>What the panel says about the subscription right after login.</summary>
/// <param name="ServerUtcOffset">The panel clock's offset from UTC, worked out from its server_info (null if it did not say).</param>
public sealed record AccountInfo(
    string Status,
    DateTimeOffset? ExpiresAt,
    bool IsTrial,
    int? MaxConnections,
    int? ActiveConnections,
    IReadOnlyList<string> AllowedOutputFormats,
    TimeSpan? ServerUtcOffset = null)
{
    public bool IsActive => string.Equals(Status, "Active", StringComparison.OrdinalIgnoreCase);
}

public sealed record LiveCategory(string Id, string Name);

public sealed record LiveChannel(
    long StreamId,
    string Name,
    long? Number,
    string CategoryId,
    string? LogoUrl,
    string? EpgChannelId,
    bool HasArchive)
{
    /// <summary>Other categories the panel also lists this channel under (newer panels send category_ids).</summary>
    public IReadOnlyList<string> ExtraCategoryIds { get; init; } = [];
}
