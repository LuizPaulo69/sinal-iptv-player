using System.Net;
using IptvPlayer.Core;

namespace IptvPlayer.App.Services;

/// <summary>Where the app keeps its files: %LOCALAPPDATA%\IptvPlayer unless --dados says otherwise.</summary>
public sealed class AppPaths(string root)
{
    public string Root { get; } = root;
    public string Logs => Path.Combine(Root, "logs");
    public string AccountFile => Path.Combine(Root, "conta.dat");
    public string Logos => Path.Combine(Root, "logos");
    public string Posters => Path.Combine(Root, "capas");
    public string SettingsFile => Path.Combine(Root, "configuracoes.json");

    public static string DefaultRoot =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "IptvPlayer");
}

/// <summary>Command-line switches. Only the self-test uses them; a normal launch passes none.</summary>
public sealed class StartupOptions
{
    public string? DataDir { get; private init; }
    public string? AutoTestDir { get; private init; }
    public string? Server { get; private init; }
    public string? Username { get; private init; }
    public string? Password { get; private init; }
    public int Category { get; private init; }
    public bool Remember { get; private init; }
    public bool SignOut { get; private init; }
    public bool CloseWhilePlaying { get; private init; }
    public bool DoubleClick { get; private init; }
    public bool Scroll { get; private init; }
    public string? Search { get; private init; }
    public bool Tracks { get; private init; }
    public int WatchSeconds { get; private init; }
    public bool FullScreen { get; private init; }
    public IReadOnlyList<int> Favorites { get; private init; } = [];
    public bool Recents { get; private init; }
    public bool Guide { get; private init; }
    public bool Movies { get; private init; }
    public bool Series { get; private init; }
    public bool Settings { get; private init; }

    /// <summary>Where the self-test asks for the newest version (a fake GitHub); without it the check is off in the self-test.</summary>
    public string? UpdatesUrl { get; private init; }
    public string AccountFile { get; set; } = "";
    public IReadOnlyList<int> Channels { get; private init; } = [0];

    public static StartupOptions Parse(string[] args)
    {
        string? Value(string name)
        {
            var i = Array.FindIndex(args, a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase));
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }

        List<int>? Numbers(string name) => Value(name)?
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => int.TryParse(s, out var n) ? n : -1)
            .Where(n => n >= 0)
            .ToList();
        bool Flag(string name) => args.Contains(name, StringComparer.OrdinalIgnoreCase);

        var channels = Numbers("--canais");

        return new StartupOptions
        {
            DataDir = Value("--dados"),
            AutoTestDir = Value("--autoteste"),
            Server = Value("--servidor"),
            Username = Value("--usuario"),
            Password = Value("--senha"),
            Category = int.TryParse(Value("--categoria"), out var c) ? c : 0,
            Remember = args.Contains("--lembrar", StringComparer.OrdinalIgnoreCase),
            SignOut = args.Contains("--sair", StringComparer.OrdinalIgnoreCase),
            CloseWhilePlaying = args.Contains("--fechar-tocando", StringComparer.OrdinalIgnoreCase),
            DoubleClick = Flag("--clique-duplo"),
            Scroll = Flag("--rolar"),
            Search = Value("--busca"),
            Tracks = Flag("--faixas"),
            WatchSeconds = int.TryParse(Value("--observar"), out var w) ? w : 0,
            FullScreen = Flag("--tela-cheia"),
            Favorites = Numbers("--favoritar") ?? [],
            Recents = Flag("--recentes"),
            Guide = Flag("--guia"),
            Movies = Flag("--filmes"),
            Series = Flag("--series"),
            Settings = Flag("--configuracoes"),
            UpdatesUrl = Value("--atualizacoes"),
            Channels = channels is { Count: > 0 } ? channels : [0],
        };
    }
}

public static class Http
{
    /// <summary>
    /// The same user agent VLC sends when it plays the stream, so the panel sees one consistent client.
    /// </summary>
    public const string UserAgent = "VLC/3.0.24 LibVLC/3.0.24";

    public static HttpClient Create()
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            ConnectTimeout = TimeSpan.FromSeconds(10),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        };
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(45) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
        return client;
    }

    /// <summary>
    /// For the programme guide, which can take minutes to arrive: no overall time limit here
    /// (the guide downloader stops a download that goes quiet).
    /// </summary>
    public static HttpClient CreateForGuide()
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            ConnectTimeout = TimeSpan.FromSeconds(15),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        };
        var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
        return client;
    }
}
