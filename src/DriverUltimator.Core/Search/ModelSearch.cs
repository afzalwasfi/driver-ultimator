namespace DriverUltimator.Core.Search;

/// <summary>
/// A model as the search sees it: the catalog key, the names the vendor sells it under (the first is the
/// main one) and extra words that also match it without being shown, such as the vendor or brand name.
/// The text is prepared once, so repeated searches over thousands of models stay fast.
/// </summary>
internal sealed class ModelEntry
{
    public ModelEntry(string key, IReadOnlyList<string> names, IEnumerable<string>? extraWords = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(names);
        if (names.Count == 0)
        {
            throw new ArgumentException("A model needs at least one name.", nameof(names));
        }

        Key = key;
        Names = names;
        KeyText = SearchText.Compact(key);
        NameTexts = names.Select(n => new SearchText(n)).ToList();
        ExtraWords = new HashSet<string>(
            (extraWords ?? []).SelectMany(SearchText.Words),
            StringComparer.Ordinal);
    }

    public string Key { get; }

    public IReadOnlyList<string> Names { get; }

    internal string KeyText { get; }

    internal IReadOnlyList<SearchText> NameTexts { get; }

    internal IReadOnlySet<string> ExtraWords { get; }
}

/// <summary>
/// Finds and ranks models by name or key. A model matches when one of its names (helped by its key and
/// extra words) contains every query word, ignoring case and punctuation; "840g5" also matches "840 G5".
/// Ranking: an exact key match first, then names where every word is a whole word, then names where every
/// word starts a word, then any other match; shorter names before longer ones.
/// </summary>
internal static class ModelSearch
{
    public static IReadOnlyList<ModelMatch> Find(IEnumerable<ModelEntry> models, string query, int limit, string catalogId, string vendor)
    {
        ArgumentNullException.ThrowIfNull(models);
        var words = SearchText.Words(query ?? string.Empty).ToList();
        if (words.Count == 0 || limit <= 0)
        {
            return [];
        }

        var wholeQuery = string.Concat(words);
        var hits = new List<(ModelEntry Model, int NameIndex, bool ExactKey, int Quality)>();
        foreach (var model in models)
        {
            var bestIndex = -1;
            var bestQuality = SearchText.NoMatch;
            for (var i = 0; i < model.NameTexts.Count; i++)
            {
                var quality = Quality(model, model.NameTexts[i], words);
                if (quality > bestQuality ||
                    (quality == bestQuality && quality != SearchText.NoMatch && model.Names[i].Length < model.Names[bestIndex].Length))
                {
                    bestIndex = i;
                    bestQuality = quality;
                }
            }

            if (bestQuality != SearchText.NoMatch)
            {
                hits.Add((model, bestIndex, string.Equals(model.KeyText, wholeQuery, StringComparison.Ordinal), bestQuality));
            }
        }

        return hits
            .OrderByDescending(h => h.ExactKey)
            .ThenByDescending(h => h.Quality)
            .ThenBy(h => h.Model.Names[h.NameIndex].Length)
            .ThenBy(h => h.Model.Names[h.NameIndex], StringComparer.OrdinalIgnoreCase)
            .ThenBy(h => h.Model.Key, StringComparer.OrdinalIgnoreCase)
            .Take(limit)
            .Select(h => new ModelMatch(catalogId, vendor, h.Model.Names[h.NameIndex], h.Model.Key)
            {
                Aliases = h.Model.Names.Where((_, i) => i != h.NameIndex).ToList(),
            })
            .ToList();
    }

    /// <summary>The weakest word's match against one name, the key (whole word only) or the extra words.</summary>
    private static int Quality(ModelEntry model, SearchText name, IReadOnlyList<string> words)
    {
        var weakest = SearchText.WholeWord;
        foreach (var word in words)
        {
            var quality = string.Equals(word, model.KeyText, StringComparison.Ordinal) || model.ExtraWords.Contains(word)
                ? SearchText.WholeWord
                : name.Find(word);
            if (quality == SearchText.NoMatch)
            {
                return SearchText.NoMatch;
            }

            weakest = Math.Min(weakest, quality);
        }

        return weakest;
    }
}

/// <summary>
/// A name split into lower-case letter-and-digit words, kept as one string without separators plus the
/// positions where words start and end, so a query word can match across a word gap ("840g5").
/// </summary>
internal sealed class SearchText
{
    /// <summary>Match qualities, weakest to strongest.</summary>
    public const int NoMatch = -1;

    public const int Inside = 0;

    public const int WordStart = 1;

    public const int WholeWord = 2;

    private readonly string _compact;
    private readonly bool[] _starts;
    private readonly bool[] _ends;

    public SearchText(string text)
    {
        var words = Words(text).ToList();
        _compact = string.Concat(words);
        _starts = new bool[_compact.Length + 1];
        _ends = new bool[_compact.Length + 1];
        var position = 0;
        foreach (var word in words)
        {
            _starts[position] = true;
            position += word.Length;
            _ends[position] = true;
        }
    }

    /// <summary>The lower-case runs of letters and digits in <paramref name="text"/>.</summary>
    public static IEnumerable<string> Words(string text)
    {
        var start = -1;
        for (var i = 0; i <= text.Length; i++)
        {
            var isWordChar = i < text.Length && char.IsLetterOrDigit(text[i]);
            if (isWordChar && start < 0)
            {
                start = i;
            }
            else if (!isWordChar && start >= 0)
            {
                yield return text[start..i].ToLowerInvariant();
                start = -1;
            }
        }
    }

    /// <summary>The words of <paramref name="text"/> joined without separators.</summary>
    public static string Compact(string text) => string.Concat(Words(text));

    /// <summary>How well <paramref name="word"/> matches: whole words, the start of a word, inside a word, or not at all.</summary>
    public int Find(string word)
    {
        var best = NoMatch;
        for (var at = _compact.IndexOf(word, StringComparison.Ordinal); at >= 0; at = _compact.IndexOf(word, at + 1, StringComparison.Ordinal))
        {
            var quality = !_starts[at] ? Inside : _ends[at + word.Length] ? WholeWord : WordStart;
            if (quality > best)
            {
                best = quality;
                if (best == WholeWord)
                {
                    break;
                }
            }
        }

        return best;
    }
}
