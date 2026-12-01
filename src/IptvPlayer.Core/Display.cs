using System.Globalization;
using IptvPlayer.Core.Xtream;

namespace IptvPlayer.Core;

/// <summary>A failed channel, as shown on screen: a short title and one or two sentences under it.</summary>
public sealed record PlaybackProblem(string Title, string Detail);

/// <summary>Turns raw data into the short Portuguese texts shown on screen.</summary>
public static class Display
{
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    /// <summary>
    /// What to tell the user when a channel does not open. <paramref name="cause"/> is an HTTP status
    /// ("404"), <see cref="VlcLog.NoConnection"/>, or null when VLC gave no reason.
    /// </summary>
    public static PlaybackProblem Problem(string? cause) => cause switch
    {
        "404" or "410" => new("Este canal não está no ar agora.",
            $"O servidor do provedor respondeu que ele não está disponível no momento (erro {cause}). " +
            "Tente mais tarde ou escolha outro."),
        "401" or "403" or "509" => new("O servidor recusou este canal.",
            "Pode ser o limite de telas da sua conta (feche o canal em outros aparelhos) " +
            $"ou um bloqueio do provedor (erro {cause})."),
        VlcLog.NoConnection => new("Não consegui chegar ao servidor do canal.",
            "O servidor que transmite este canal não respondeu. Tente de novo ou escolha outro."),
        { Length: 3 } code when code[0] == '5' => new("O servidor do provedor deu erro.",
            $"Ele respondeu com erro {code}. Tente de novo em instantes."),
        { Length: 3 } code => new("Não consegui abrir este canal.",
            $"O servidor respondeu com erro {code}. Tente de novo ou escolha outro."),
        _ => new("Não consegui abrir este canal.",
            "Ele pode estar fora do ar, ou o servidor recusou a conexão (por exemplo, se outra tela já está assistindo)."),
    };

    /// <summary>The same for a movie or an episode.</summary>
    public static PlaybackProblem VodProblem(string? cause) => cause switch
    {
        "404" or "410" => new("Este vídeo não está disponível agora.",
            $"O servidor do provedor respondeu que ele não existe mais ou saiu do ar (erro {cause}). Tente outro."),
        "401" or "403" or "509" => new("O servidor recusou este vídeo.",
            "Pode ser o limite de telas da sua conta (feche o que estiver tocando em outros aparelhos) " +
            $"ou um bloqueio do provedor (erro {cause})."),
        VlcLog.NoConnection => new("Não consegui chegar ao servidor do vídeo.",
            "O servidor que guarda este vídeo não respondeu. Tente de novo daqui a pouco."),
        { Length: 3 } code when code[0] == '5' => new("O servidor do provedor deu erro.",
            $"Ele respondeu com erro {code}. Tente de novo em instantes."),
        { Length: 3 } code => new("Não consegui abrir este vídeo.",
            $"O servidor respondeu com erro {code}. Tente de novo ou escolha outro."),
        _ => new("Não consegui abrir este vídeo.",
            "O arquivo pode estar fora do ar ou num formato que o provedor não entrega. Tente de novo ou escolha outro."),
    };

    public static string AccountSummary(AccountInfo info, DateTimeOffset now)
    {
        var parts = new List<string>();

        if (!info.IsActive)
        {
            parts.Add("Assinatura " + (info.Status.ToLowerInvariant() switch
            {
                "expired" => "vencida",
                "banned" => "bloqueada",
                "disabled" => "desativada",
                _ => info.Status,
            }));
        }
        else
        {
            parts.Add(info.IsTrial ? "Assinatura de teste" : "Assinatura ativa");
        }

        if (info.ExpiresAt is { } exp)
        {
            var date = exp.ToLocalTime().ToString("dd/MM/yyyy", PtBr);
            parts.Add(exp < now ? $"venceu em {date}" : $"vence em {date}");
        }
        else
        {
            parts.Add("sem data de vencimento");
        }

        if (info.MaxConnections is { } max and > 0)
            parts.Add(max == 1 ? "1 tela por vez" : $"{max} telas ao mesmo tempo");

        return string.Join(" · ", parts);
    }

    private static readonly Dictionary<string, string> Languages = BuildLanguages();

    /// <summary>
    /// VLC's track names ("Track 2 - [English]", "Disable", "Track 1 - Dolby - [por]") in Portuguese:
    /// "Faixa 2 · Inglês", "Desativado", "Faixa 1 · Dolby · Português".
    /// </summary>
    public static string TrackLabel(string? vlcName)
    {
        var name = vlcName?.Trim() ?? "";
        if (name.Length == 0) return "Faixa sem nome";
        if (name.Equals("Disable", StringComparison.OrdinalIgnoreCase) || name.Equals("Disabled", StringComparison.OrdinalIgnoreCase))
            return "Desativado";

        var parts = new List<string>();
        foreach (var raw in name.Split(" - ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var part = raw.Trim('[', ']', ' ');
            if (part.Length == 0) continue;
            if (part.StartsWith("Track ", StringComparison.OrdinalIgnoreCase))
                part = "Faixa " + part[6..].Trim();
            else if (Languages.TryGetValue(part.ToLowerInvariant(), out var language))
                part = language;
            parts.Add(part);
        }
        return parts.Count == 0 ? name : string.Join(" · ", parts);
    }

    private static Dictionary<string, string> BuildLanguages()
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        void Add(string label, params string[] keys)
        {
            foreach (var k in keys) map[k] = label;
        }
        Add("Português", "portuguese", "por", "pt", "pob", "pt-br", "brazilian portuguese");
        Add("Inglês", "english", "eng", "en");
        Add("Espanhol", "spanish", "spa", "es", "castilian");
        Add("Francês", "french", "fre", "fra", "fr");
        Add("Italiano", "italian", "ita", "it");
        Add("Alemão", "german", "ger", "deu", "de");
        Add("Japonês", "japanese", "jpn", "ja");
        Add("Coreano", "korean", "kor", "ko");
        Add("Chinês", "chinese", "chi", "zho", "zh");
        Add("Russo", "russian", "rus", "ru");
        Add("Árabe", "arabic", "ara", "ar");
        Add("Holandês", "dutch", "dut", "nld", "nl");
        Add("Polonês", "polish", "pol", "pl");
        Add("Turco", "turkish", "tur", "tr");
        Add("Original", "original", "qaa", "mul");
        Add("Idioma não informado", "undetermined", "und", "unknown");
        return map;
    }

    /// <summary>LibVLC codec fourcc (VLC_FOURCC packs the four chars little-endian) to a readable name.</summary>
    public static string CodecName(uint fourcc)
    {
        Span<char> chars = stackalloc char[4];
        for (var i = 0; i < 4; i++)
        {
            var b = (byte)(fourcc >> (8 * i));
            chars[i] = b is >= 32 and < 127 ? (char)b : ' ';
        }
        var code = new string(chars).Trim();

        return code.ToLowerInvariant() switch
        {
            "h264" or "avc1" or "x264" => "H.264",
            "hevc" or "h265" or "hev1" or "hvc1" => "H.265 (HEVC)",
            "mpgv" or "mp2v" or "mpg2" => "MPEG-2",
            "mp4v" => "MPEG-4",
            "av01" => "AV1",
            "vp90" or "vp09" => "VP9",
            "a52" or "ac-3" => "AC3 (Dolby)",
            "eac3" => "E-AC3 (Dolby)",
            "mp4a" => "AAC",
            "mpga" or "mp3" or "mp2a" => "MP2/MP3",
            "opus" => "Opus",
            "dts" => "DTS",
            "" => "?",
            _ => code.ToUpperInvariant(),
        };
    }
}
