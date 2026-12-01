using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using IptvPlayer.Core.Xtream;

namespace IptvPlayer.Core.Library;

public sealed record RecentChannel(long Id, DateTimeOffset At);

/// <summary>What the app remembers about how this account is used. Saved per account.</summary>
public sealed class Profile
{
    public const int MaxRecents = 40;

    /// <summary>Favorite channel ids, in the order they were added.</summary>
    public List<long> Favorites { get; set; } = [];

    /// <summary>Channels watched, most recent first.</summary>
    public List<RecentChannel> Recents { get; set; } = [];

    /// <summary>The format ("ts" or "m3u8") that opened each channel last time.</summary>
    public Dictionary<long, string> Formats { get; set; } = [];

    /// <summary>The audio track the user picked for each channel, by the name VLC gives it.</summary>
    public Dictionary<long, string> AudioTracks { get; set; } = [];

    public int Volume { get; set; } = 80;
    public bool Muted { get; set; }
    public string? LastCategoryId { get; set; }

    /// <summary>Favorite movies and series, in the order they were added.</summary>
    public List<long> FavoriteMovies { get; set; } = [];
    public List<long> FavoriteSeries { get; set; } = [];

    /// <summary>How far each movie ("f…") and episode ("e…") was watched. See <see cref="Vod.WatchRules"/>.</summary>
    public Dictionary<string, Vod.WatchState> Watching { get; set; } = [];

    public const int MaxWatching = 600;

    /// <summary>Categories hidden in Configurações (ids of the provider), for live channels, movies and series.</summary>
    public List<string> HiddenLiveCategories { get; set; } = [];
    public List<string> HiddenMovieCategories { get; set; } = [];
    public List<string> HiddenSeriesCategories { get; set; } = [];

    /// <summary>
    /// Minutes added to every time of this account's guide (see <see cref="Epg.TvGuide.Shift"/>). It belongs
    /// to the account because it corrects the provider's guide.
    /// </summary>
    public int GuideShiftMinutes { get; set; }

    public const int MaxGuideShiftMinutes = 12 * 60;

    public Vod.WatchState? Progress(string key) => Watching.GetValueOrDefault(key);

    public void SetProgress(string key, Vod.WatchState state)
    {
        Watching[key] = state;
        if (Watching.Count <= MaxWatching) return;
        foreach (var old in Watching.OrderBy(kv => kv.Value.At).Take(Watching.Count - MaxWatching).Select(kv => kv.Key).ToList())
            Watching.Remove(old);
    }

    /// <summary>
    /// What is being watched, most recent first. A movie shows up while it is halfway. A series shows
    /// up once, with its latest episode (halfway, just started, or finished with more to come), as
    /// long as something of it was really watched (a 20-second peek does not count) and the last
    /// episode it has was not watched to the end.
    /// </summary>
    public IReadOnlyList<(string Key, Vod.WatchState State)> ContinueWatching(int max = 40)
    {
        var watchedSeries = Watching.Values
            .Where(s => s.SeriesId is not null && (s.Finished || s.PositionMs >= Vod.WatchRules.MinResumeMs))
            .Select(s => s.SeriesId!.Value)
            .ToHashSet();
        var seenSeries = new HashSet<long>();
        var list = new List<(string, Vod.WatchState)>();
        foreach (var (key, state) in Watching.OrderByDescending(kv => kv.Value.At))
        {
            if (state.SeriesId is { } series)
            {
                if (!seenSeries.Add(series) || !watchedSeries.Contains(series)) continue;
                if (state is { Finished: true, IsLastEpisode: true }) continue;
            }
            else if (state.Finished || state.PositionMs < Vod.WatchRules.MinResumeMs)
            {
                continue;
            }
            list.Add((key, state));
            if (list.Count >= max) break;
        }
        return list;
    }

    public bool IsFavorite(long id) => Favorites.Contains(id);

    /// <summary>Adds or removes; returns whether the channel is a favorite now.</summary>
    public bool ToggleFavorite(long id)
    {
        if (Favorites.Remove(id)) return false;
        Favorites.Add(id);
        return true;
    }

    public void AddRecent(long id, DateTimeOffset at)
    {
        Recents.RemoveAll(r => r.Id == id);
        Recents.Insert(0, new RecentChannel(id, at));
        if (Recents.Count > MaxRecents) Recents.RemoveRange(MaxRecents, Recents.Count - MaxRecents);
    }
}

public sealed class ProfileStore(string filePath)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    public string FilePath { get; } = filePath;

    /// <summary>A fresh profile when there is none yet or the file cannot be read.</summary>
    public Profile Load()
    {
        if (!File.Exists(FilePath)) return new Profile();
        try
        {
            var profile = JsonSerializer.Deserialize<Profile>(JsonBytes.WithoutBom(File.ReadAllBytes(FilePath)), Json) ?? new Profile();
            // Saved by an older version, or edited by hand: lists that came as null, a shift out of range.
            profile.Favorites ??= [];
            profile.Recents ??= [];
            profile.Formats ??= [];
            profile.AudioTracks ??= [];
            profile.FavoriteMovies ??= [];
            profile.FavoriteSeries ??= [];
            profile.Watching ??= [];
            profile.HiddenLiveCategories ??= [];
            profile.HiddenMovieCategories ??= [];
            profile.HiddenSeriesCategories ??= [];
            profile.GuideShiftMinutes = Math.Clamp(profile.GuideShiftMinutes, -Profile.MaxGuideShiftMinutes, Profile.MaxGuideShiftMinutes);
            return profile;
        }
        catch (Exception e) when (e is JsonException or IOException)
        {
            Log.Warn("Não consegui ler o perfil salvo; começando um novo", e);
            return new Profile();
        }
    }

    /// <summary>Serializes now (call on the thread that changes the profile); <see cref="Write"/> can run anywhere.</summary>
    public static byte[] Snapshot(Profile profile) => JsonSerializer.SerializeToUtf8Bytes(profile, Json);

    public void Write(byte[] snapshot)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        var tmp = FilePath + ".tmp";
        File.WriteAllBytes(tmp, snapshot);
        File.Move(tmp, FilePath, overwrite: true);
    }
}

/// <summary>Where one account's data lives: %LOCALAPPDATA%\IptvPlayer\contas\&lt;key&gt;.</summary>
public sealed class AccountData
{
    public AccountData(string appRoot, XtreamAccount account)
    {
        Directory = Path.Combine(appRoot, "contas", Key(account));
        Catalog = new CatalogStore(Path.Combine(Directory, "lista.json"));
        Profile = new ProfileStore(Path.Combine(Directory, "perfil.json"));
        Guide = new Epg.GuideStore(Path.Combine(Directory, "guia"));
        Vod = new Vod.VodStore(Path.Combine(Directory, "filmes.json"), Path.Combine(Directory, "series.json"));
    }

    public string Directory { get; }
    public CatalogStore Catalog { get; }
    public ProfileStore Profile { get; }
    public Epg.GuideStore Guide { get; }
    public Vod.VodStore Vod { get; }

    /// <summary>A short, stable folder name for server + user. The password is not part of it.</summary>
    public static string Key(XtreamAccount account)
    {
        var raw = Encoding.UTF8.GetBytes(account.Server.ToLowerInvariant() + "\n" + account.Username);
        return Convert.ToHexStringLower(SHA256.HashData(raw))[..16];
    }
}
