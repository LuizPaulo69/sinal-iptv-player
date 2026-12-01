namespace IptvPlayer.Core.Library;

/// <summary>
/// Search over a fixed list of names: every word typed must appear, ignoring case and accents. Matches
/// at the start of a word come first ("sp" finds "TV SP" before "Esportes"); ties keep the list order.
/// Shared by channels, movies and series.
/// </summary>
public sealed class NameIndex
{
    private readonly string[] _keys;        // " sao paulo hd": leading space marks word starts
    private readonly string[] _compactKeys; // "saopaulohd": lets "canal2" find "Canal 2"

    public NameIndex(IReadOnlyList<string> names)
    {
        _keys = new string[names.Count];
        _compactKeys = new string[names.Count];
        for (var i = 0; i < names.Count; i++)
        {
            var key = TextSearch.Normalize(names[i]);
            _keys[i] = " " + key;
            _compactKeys[i] = key.Replace(" ", "", StringComparison.Ordinal);
        }
    }

    /// <summary>Positions of the matching names, best first.</summary>
    public IReadOnlyList<int> Search(string? query, int max)
    {
        var terms = TextSearch.Normalize(query).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (terms.Length == 0) return [];

        var hits = new List<(int Score, int Index)>();
        for (var i = 0; i < _keys.Length; i++)
        {
            var score = 0;
            foreach (var term in terms)
            {
                if (_keys[i].Contains(" " + term, StringComparison.Ordinal)) continue;          // word start
                if (_keys[i].Contains(term, StringComparison.Ordinal)) { score += 1; continue; } // inside a word
                if (_compactKeys[i].Contains(term, StringComparison.Ordinal)) { score += 2; continue; }
                score = -1;
                break;
            }
            if (score >= 0) hits.Add((score, i));
        }

        return hits
            .OrderBy(h => h.Score)
            .ThenBy(h => h.Index)
            .Take(max)
            .Select(h => h.Index)
            .ToList();
    }
}
