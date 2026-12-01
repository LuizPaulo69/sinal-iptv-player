using System.Text.Json;

namespace IptvPlayer.Core.Settings;

/// <summary>
/// What is chosen in Configurações and is not tied to an account. Saved in configuracoes.json. A value
/// that is missing or makes no sense reads as the default (see <see cref="Normalize"/>), so a damaged or
/// hand-edited file never stops the app.
/// </summary>
public sealed class AppSettings
{
    public const int DefaultBufferMs = 2000;

    /// <summary>The buffer sizes offered on screen.</summary>
    public static IReadOnlyList<int> BufferChoices { get; } = [1000, 2000, 5000, 10000];

    /// <summary>VLC's DirectSound output: closes in ~100 ms when switching channels (the default).</summary>
    public const string DirectSound = "directsound";

    /// <summary>VLC's own default output on Windows (WASAPI), which took 650-850 ms to close.</summary>
    public const string WindowsAudio = "wasapi";

    /// <summary>Audio and subtitle languages offered on screen, as VLC takes them (ISO 639-1).</summary>
    public static IReadOnlyList<string> Languages { get; } = ["pt", "en"];

    /// <summary>Subtitles never turn on by themselves, not even the ones a file marks as default.</summary>
    public const string SubtitlesOff = "none";

    /// <summary>How much of a stream VLC holds before showing it, in milliseconds.</summary>
    public int BufferMs { get; set; } = DefaultBufferMs;

    /// <summary>Decode on the graphics card (VLC's default) or, when false, on the processor.</summary>
    public bool HardwareDecoding { get; set; } = true;

    /// <summary><see cref="DirectSound"/> or <see cref="WindowsAudio"/>. Takes effect the next time the app opens.</summary>
    public string AudioOutput { get; set; } = DirectSound;

    /// <summary>"" picks the track the stream marks as main; otherwise one of <see cref="Languages"/>.</summary>
    public string AudioLanguage { get; set; } = "";

    /// <summary>"" shows only what the file asks for; <see cref="SubtitlesOff"/>; or one of <see cref="Languages"/>.</summary>
    public string SubtitleLanguage { get; set; } = "";

    /// <summary>At the end of an episode, the next one starts after a short countdown.</summary>
    public bool AutoNextEpisode { get; set; } = true;

    /// <summary>When the app opens, the channel watched last starts playing.</summary>
    public bool PlayLastChannelOnStart { get; set; }

    /// <summary>Ask GitHub, at most once a day, whether there is a newer version.</summary>
    public bool CheckForUpdates { get; set; } = true;

    public DateTimeOffset? LastUpdateCheck { get; set; }

    /// <summary>The newest version the last check found ("0.6.0") and its page, to keep telling about it offline.</summary>
    public string? NewestVersion { get; set; }
    public string? NewestVersionUrl { get; set; }

    /// <summary>Puts every value back in range. Called after loading and after each change.</summary>
    public void Normalize()
    {
        BufferMs = Math.Clamp(BufferMs, 300, 60_000);
        AudioOutput = AudioOutput?.Trim().ToLowerInvariant() == WindowsAudio ? WindowsAudio : DirectSound;
        AudioLanguage = Known(AudioLanguage, allowOff: false);
        SubtitleLanguage = Known(SubtitleLanguage, allowOff: true);
        if (NewestVersion is not null && UpdateVersion.Parse(NewestVersion) is null)
        {
            NewestVersion = null;
            NewestVersionUrl = null;
        }
    }

    private static string Known(string? code, bool allowOff)
    {
        var c = code?.Trim().ToLowerInvariant() ?? "";
        if (allowOff && c == SubtitlesOff) return c;
        return Languages.Contains(c) ? c : "";
    }

    /// <summary>
    /// The options VLC gets for each stream opened (":network-caching=2000" and the like). The ones
    /// that only repeat VLC's default are left out.
    /// </summary>
    public IReadOnlyList<string> MediaOptions()
    {
        var options = new List<string> { $":network-caching={BufferMs}" };
        if (!HardwareDecoding) options.Add(":avcodec-hw=none");
        if (AudioLanguage.Length > 0) options.Add(":audio-language=" + AudioLanguage);
        if (SubtitleLanguage.Length > 0) options.Add(":sub-language=" + SubtitleLanguage);
        return options;
    }

    public AppSettings Clone() => (AppSettings)MemberwiseClone();
}

/// <summary>Version numbers of the app, as written in tags ("v0.5.0") and in the program ("0.5.0").</summary>
public static class UpdateVersion
{
    /// <summary>"v0.5.0", "0.5", "V1.2.3-beta" → the numbers; anything else → null.</summary>
    public static Version? Parse(string? text)
    {
        var s = text?.Trim() ?? "";
        if (s.StartsWith('v') || s.StartsWith('V')) s = s[1..];
        var cut = s.IndexOfAny(['-', '+', ' ']);
        if (cut >= 0) s = s[..cut];
        if (!Version.TryParse(s, out var v) || v.Major < 0) return null;
        // 0.5 and 0.5.0 are the same version.
        return new Version(v.Major, v.Minor, Math.Max(0, v.Build));
    }

    public static bool IsNewer(Version candidate, Version current) =>
        new Version(candidate.Major, candidate.Minor, Math.Max(0, candidate.Build))
        > new Version(current.Major, current.Minor, Math.Max(0, current.Build));

    public static string Text(Version v) => $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}";
}

/// <summary>Reads and writes configuracoes.json.</summary>
public sealed class SettingsStore(string filePath)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    public string FilePath { get; } = filePath;

    /// <summary>The saved settings, or the defaults when there is no file or it cannot be read.</summary>
    public AppSettings Load()
    {
        AppSettings settings;
        try
        {
            settings = File.Exists(FilePath)
                ? JsonSerializer.Deserialize<AppSettings>(JsonBytes.WithoutBom(File.ReadAllBytes(FilePath)), Json) ?? new AppSettings()
                : new AppSettings();
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            Log.Warn("Não consegui ler as configurações; usando as de fábrica", e);
            settings = new AppSettings();
        }
        settings.Normalize();
        return settings;
    }

    public void Save(AppSettings settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        var tmp = FilePath + ".tmp";
        File.WriteAllBytes(tmp, JsonSerializer.SerializeToUtf8Bytes(settings, Json));
        File.Move(tmp, FilePath, overwrite: true);
    }
}
