using System.Globalization;
using System.Xml;

namespace IptvPlayer.Core.Epg;

public sealed record XmltvChannel(string Id, IReadOnlyList<string> Names);

/// <summary><see cref="Stop"/> is null when the guide left it out (the next programme's start is used then).</summary>
public sealed record XmltvProgramme(string Channel, DateTimeOffset Start, DateTimeOffset? Stop, string Title, string? Description);

/// <param name="CutShort">The file broke off or had a bad spot; what came before it was read.</param>
public sealed record XmltvReadResult(int Channels, int Programmes, bool CutShort, string? Problem);

/// <summary>
/// Reads an XMLTV guide as a stream, one element at a time: provider guides reach hundreds of
/// megabytes and are never loaded whole. DTDs and external entities are ignored.
/// </summary>
public static class XmltvReader
{
    public static XmltvReadResult Read(Stream stream, Action<XmltvChannel>? onChannel, Action<XmltvProgramme> onProgramme,
        CancellationToken ct = default)
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Ignore,
            XmlResolver = null,
            IgnoreComments = true,
            IgnoreWhitespace = true,
            IgnoreProcessingInstructions = true,
            CheckCharacters = false,
            CloseInput = false,
        };

        int channels = 0, programmes = 0;
        try
        {
            using var reader = XmlReader.Create(stream, settings);
            while (reader.Read())
            {
                if (reader.NodeType != XmlNodeType.Element) continue;
                switch (reader.Name)
                {
                    case "programme":
                        if ((programmes & 1023) == 0) ct.ThrowIfCancellationRequested();
                        if (ReadProgramme(reader) is { } p)
                        {
                            programmes++;
                            onProgramme(p);
                        }
                        break;
                    case "channel":
                        if (ReadChannel(reader) is { } c)
                        {
                            channels++;
                            onChannel?.Invoke(c);
                        }
                        break;
                }
            }
            return new XmltvReadResult(channels, programmes, false, null);
        }
        catch (XmlException e)
        {
            return new XmltvReadResult(channels, programmes, true, e.Message);
        }
    }

    private static XmltvProgramme? ReadProgramme(XmlReader reader)
    {
        var channel = reader.GetAttribute("channel");
        var start = XmltvTime.Parse(reader.GetAttribute("start"));
        var stop = XmltvTime.Parse(reader.GetAttribute("stop"));
        string? title = null, titleLang = null, desc = null, descLang = null, subTitle = null;

        using (var sub = reader.ReadSubtree())
        {
            sub.Read();
            if (!sub.IsEmptyElement)
            {
                sub.Read();
                while (!sub.EOF && !(sub.NodeType == XmlNodeType.EndElement && sub.Depth == 0))
                {
                    if (sub.NodeType != XmlNodeType.Element)
                    {
                        sub.Read();
                        continue;
                    }
                    switch (sub.Name)
                    {
                        case "title":
                        {
                            var lang = sub.GetAttribute("lang");
                            var text = ReadText(sub);
                            if (Better(text, lang, title, titleLang))
                            {
                                title = text;
                                titleLang = lang;
                            }
                            break;
                        }
                        case "desc":
                        {
                            var lang = sub.GetAttribute("lang");
                            var text = ReadText(sub);
                            if (Better(text, lang, desc, descLang))
                            {
                                desc = text;
                                descLang = lang;
                            }
                            break;
                        }
                        case "sub-title":
                            subTitle ??= ReadText(sub);
                            break;
                        default:
                            sub.Skip();
                            break;
                    }
                }
            }
        }

        if (string.IsNullOrWhiteSpace(channel) || start is null) return null;
        title ??= "Sem título";
        if (subTitle is not null && !title.Contains(subTitle, StringComparison.OrdinalIgnoreCase))
            desc = desc is null ? subTitle : subTitle + "\n" + desc;
        return new XmltvProgramme(channel.Trim(), start.Value, stop, title, desc);
    }

    private static XmltvChannel? ReadChannel(XmlReader reader)
    {
        var id = reader.GetAttribute("id");
        var names = new List<string>();
        using (var sub = reader.ReadSubtree())
        {
            sub.Read();
            if (!sub.IsEmptyElement)
            {
                sub.Read();
                while (!sub.EOF && !(sub.NodeType == XmlNodeType.EndElement && sub.Depth == 0))
                {
                    if (sub.NodeType != XmlNodeType.Element)
                    {
                        sub.Read();
                        continue;
                    }
                    if (sub.Name == "display-name")
                    {
                        if (ReadText(sub) is { } name) names.Add(name);
                    }
                    else
                    {
                        sub.Skip();
                    }
                }
            }
        }
        return string.IsNullOrWhiteSpace(id) ? null : new XmltvChannel(id.Trim(), names);
    }

    /// <summary>Reads the element's text and moves past it.</summary>
    private static string? ReadText(XmlReader reader)
    {
        var text = reader.ReadElementContentAsString();
        return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    }

    /// <summary>The first text wins, unless a Portuguese one shows up later.</summary>
    private static bool Better(string? text, string? lang, string? current, string? currentLang)
    {
        if (text is null) return false;
        if (current is null) return true;
        return IsPortuguese(lang) && !IsPortuguese(currentLang);
    }

    private static bool IsPortuguese(string? lang) =>
        lang is not null && (lang.StartsWith("pt", StringComparison.OrdinalIgnoreCase)
                             || lang.StartsWith("por", StringComparison.OrdinalIgnoreCase));
}

/// <summary>XMLTV times: "20261128193000 -0300". Seconds and the zone are optional; no zone means UTC.</summary>
public static class XmltvTime
{
    public static DateTimeOffset? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var s = text.AsSpan().Trim();

        var digits = 0;
        while (digits < s.Length && char.IsAsciiDigit(s[digits])) digits++;
        if (digits < 12) return null;

        static int Num(ReadOnlySpan<char> part) => int.Parse(part, NumberStyles.None, CultureInfo.InvariantCulture);
        var year = Num(s[..4]);
        var month = Num(s[4..6]);
        var day = Num(s[6..8]);
        var hour = Num(s[8..10]);
        var minute = Num(s[10..12]);
        var second = digits >= 14 ? Num(s[12..14]) : 0;

        var offset = TimeSpan.Zero;
        var zone = s[digits..].Trim();
        if (zone.Length > 0 && (zone[0] == '+' || zone[0] == '-'))
        {
            Span<char> hhmm = stackalloc char[4];
            var n = 0;
            foreach (var ch in zone[1..])
            {
                if (char.IsAsciiDigit(ch) && n < 4) hhmm[n++] = ch;
                else if (ch != ':') break;
            }
            if (n == 4)
            {
                offset = new TimeSpan(Num(hhmm[..2]), Num(hhmm[2..4]), 0);
                if (zone[0] == '-') offset = -offset;
            }
        }

        try
        {
            if (second == 60) second = 59;
            return new DateTimeOffset(year, month, day, hour, minute, second, offset);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }
}
