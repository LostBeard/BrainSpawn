using System.Globalization;
using System.Text.RegularExpressions;

namespace BrainSpawn.Brain;

/// <summary>
/// What of a table the user's own words name: "How much did we sell in Rome?" names a value of the column City, and "Which city..." the column itself. Small models often leave that out when they ask for
/// something from the table, and then answer with the number for all rows.
/// </summary>
/// <param name="Values">For a column, what is named of it.</param>
/// <param name="Columns">Those whose titles are named.</param>
/// <param name="Which">Those of them that are asked for: "which city".</param>
sealed partial record Meant(IReadOnlyDictionary<int, List<Meant.Value>> Values, IReadOnlySet<int> Columns, IReadOnlySet<int> Which)
{
    /// <param name="Text">As it stands in the table.</param>
    /// <param name="All">What stands in the cells that fit. More than one: the word is a part of them.</param>
    public sealed record Value(string Text, IReadOnlySet<string> All)
    {
        public bool IsPart => All.Count != 1 || !All.Contains(Text);
        public bool Fits(string cell) => All.Contains(cell);
    }

    const int LongestQuestion = 2000, MostValues = 6;
    IReadOnlyList<string> _asked = [];

    /// <summary>Whether the question is known at all.</summary>
    public bool IsKnown => _asked.Count > 0;

    /// <summary>Whether the question has all these words, or other forms of them.</summary>
    public bool Says(string text) => Words(text) is { Count: > 0 } words && words.TrueForAll(w => _asked.Any(a => Alike(a, w) > 0));

    /// <summary>Words that stand in many questions and say nothing about which rows are meant. In other languages such a word can bring a line too much, which says what it is about.</summary>
    static readonly HashSet<string> Common = new(StringComparer.OrdinalIgnoreCase)
    {
        "about", "above", "after", "altogether", "average", "been", "before", "below", "best", "between", "column", "count", "different", "does", "each", "entries", "entry", "every", "fewer", "file", "from", "give", "have", "highest", "into",
        "largest", "least", "less", "list", "lowest", "many", "mean", "more", "most", "much", "number", "only", "other", "over", "rows", "show", "single", "smallest", "some", "table", "than", "that", "their", "them", "there", "they", "this",
        "together", "total", "under", "were", "what", "when", "where", "which", "whose", "will", "with", "would", "your",
    };

    static readonly HashSet<string> Asking = new(StringComparer.OrdinalIgnoreCase)
    {
        "which", "what", "whose", "welche", "welcher", "welches", "welchem", "welchen", "quel", "quelle", "quels", "quelles", "qu\u00E9", "cu\u00E1l", "quale", "quali", "qual", "quais", "welk", "welke", "vilken", "vilket", "vilka", "hvilken", "hvilket",
    };

    public static async Task<Meant> OfAsync(Table table, string? question, Func<ValueTask> pause)
    {
        var (values, columns, which) = (new Dictionary<int, List<Value>>(), new HashSet<int>(), new HashSet<int>());
        var asked = question is null || question.Length > LongestQuestion ? [] : Words(question);
        if (asked.Count == 0) return new(values, columns, which);
        var titled = new HashSet<int>(); // the places of the words that name columns
        for (var c = 0; c < table.Columns.Count; c++)
        {
            var title = Words(table.Columns[c].Title).Where(w => w.Length > 2).ToList();
            var places = title.ConvertAll(w => asked.FindIndex(a => Alike(a, w) > 0));
            if (places.Count == 0 || places.Contains(-1)) continue;
            columns.Add(c);
            if (places.Min() is > 0 and var first && Asking.Contains(asked[first - 1])) which.Add(c);
            titled.UnionWith(places);
        }
        var taken = new HashSet<int>(titled);
        var parts = new List<(int Column, IReadOnlyCollection<string> Values)>();
        for (var c = 0; c < table.Columns.Count; c++)
        {
            if (table.Columns[c].Kind != ColumnKind.Words || await table.ValuesAsync(c, pause) is not { } all) continue;
            var found = new List<(int At, int Length, bool Exact, string Text)>();
            foreach (var value in all)
            {
                await pause();
                if (Words(value) is not { Count: > 0 and <= 8 } words || words is [{ Length: < 3 } brief] && !asked.Contains(brief, StringComparer.Ordinal) || words is [{ Length: < 3 } small] && small != small.ToUpperInvariant()) continue; // "US", but not "no"
                for (var at = 0; at + words.Count <= asked.Count; at++)
                {
                    var alike = words.Select((w, i) => Alike(asked[at + i], w)).Min();
                    if (alike > 0 && !(words.Count == 1 && Common.Contains(asked[at]) && asked[at] != words[0])) { found.Add((at, words.Count, alike == 2, value)); break; }
                }
            }
            found.RemoveAll(f => found.Exists(o => o != f && o.At <= f.At && o.At + o.Length >= f.At + f.Length && (o.Length > f.Length || o.Exact && !f.Exact))); // Anna is not Ann, and New York is not York
            if (found.Count is > 0 and <= MostValues)
            {
                values[c] = [.. found.OrderBy(f => f.At).Select(f => new Value(f.Text, new HashSet<string>([f.Text], StringComparer.OrdinalIgnoreCase)))];
                foreach (var f in found) taken.UnionWith(Enumerable.Range(f.At, f.Length));
            }
            else if (found.Count == 0) parts.Add((c, all));
        }
        // A part of names: "bolts" of "Bolt M4" and "Bolt M5", "Miller" of "Miller and Sons"
        var left = Enumerable.Range(0, asked.Count).Where(i => !taken.Contains(i) && asked[i].Length > 3 && !Common.Contains(asked[i])).Select(i => asked[i]).ToList();
        if (left.Count > 0)
            foreach (var (c, all) in parts)
            {
                var (best, word, fitting) = (0, "", new HashSet<string>(StringComparer.OrdinalIgnoreCase));
                var length = 0L;
                foreach (var value in all)
                {
                    await pause();
                    var words = Words(value);
                    length += words.Count;
                    var with = left.Select(l => words.Find(w => w.Length > 2 && Alike(l, w) > 0)).OfType<string>().ToList();
                    if (with.Count == 0 || with.Count < best) continue;
                    if (with.Count > best) (best, word, _) = (with.Count, string.Join(' ', with), Cleared(fitting));
                    fitting.Add(value);
                }
                if (fitting.Count > 0 && fitting.Count * 2 <= all.Count && length <= all.Count * 5L) values[c] = [new(word, fitting)]; // names, and no sentences
            }
        return new(values, columns, which) { _asked = asked };

        static bool Cleared(HashSet<string> set) { set.Clear(); return true; }
    }

    static List<string> Words(string text) => [.. Word().Matches(text).Select(m => m.Value)];

    /// <summary>2: the same word. 1: another form of it, as chairs, batteries, Berliner.</summary>
    /// <param name="one">From the question.</param>
    static int Alike(string one, string other)
    {
        if (one.Equals(other, StringComparison.OrdinalIgnoreCase)) return 2;
        var (brief, longer) = one.Length < other.Length ? (one, other) : (other, one);
        if (brief.Length < 3 || !brief.All(char.IsLetter) || !longer.All(char.IsLetter)) return 0;
        if (longer.Length - brief.Length <= 2 && longer.StartsWith(brief, StringComparison.OrdinalIgnoreCase)) return longer == one || longer[brief.Length..].ToLowerInvariant() is "s" or "es" or "n" or "en" or "e" ? 1 : 0; // "Ital" is not Italy
        return brief.EndsWith('y') && longer.EndsWith("ies", StringComparison.OrdinalIgnoreCase) && longer.Length == brief.Length + 2 && longer.StartsWith(brief[..^1], StringComparison.OrdinalIgnoreCase) ? 1 : 0;
    }

    [GeneratedRegex(@"[\p{L}\p{N}][\p{L}\p{M}\p{N}]*")]
    private static partial Regex Word();
}
