using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace BrainSpawn.Brain;

/// <summary>A file that the user has added to a chat, as far as a model can read it.</summary>
/// <param name="Id">32 hexadecimal digits.</param>
/// <param name="Pages">Its text. A file without pages has one.</param>
/// <param name="Cut">There was more in it than is kept.</param>
/// <param name="Sheets">The names of its tables: each is a page. Null: it is no file with tables.</param>
public sealed record TextFile(string Id, string Name, List<string> Pages, bool Cut = false, List<string>? Sheets = null)
{
    /// <summary>Its pages are tables, with the titles of the columns at the beginning.</summary>
    [JsonIgnore] public bool HasTables => Sheets is not null || Path.GetExtension(Name).ToLowerInvariant() is ".csv" or ".tsv" or ".tab";

    /// <summary>In characters: about a thousand pages.</summary>
    public const int Longest = 3_000_000;
}

/// <param name="Page">From 1. 0: the file has no pages.</param>
/// <param name="Place">Its place among all passages of its file.</param>
/// <param name="Titles">Those of the columns, when it is from the middle of a table: "Miller | 43" says little without them.</param>
public sealed record Passage(int Page, int Place, string Text, string? Titles = null);

/// <summary>
/// What a model gets of a file. One that is short enough it reads as a whole. Of a longer one it gets with each question the passages that share the most telling words with it (BM25), in the order in
/// which they stand there. That needs no other model and works in every language. One of these is made for each file and kept, because going through a thousand pages takes a while.
/// </summary>
public sealed partial class Passages
{
    /// <summary>In characters. Long enough to be understood alone, short enough that several fit into a small model.</summary>
    const int Usual = 700;

    /// <summary>How much of what a model can read at once may be from files, in tokens. The rest is for the chat and the answer.</summary>
    public static int Room(int context) => Math.Min(context / 3, 6000); // reading more than that takes a small graphics chip minutes

    readonly Dictionary<string, List<(int Place, int Times)>> _with = []; // the passages that have a word
    readonly List<int> _lengths = [];
    readonly List<Passage> _all = [];
    double _usual = 1;

    Passages() { }

    /// <param name="tables">See <see cref="TextFile.HasTables"/>.</param>
    public Passages(IReadOnlyList<string> pages, bool tables = false)
    {
        foreach (var _ in Take(pages, tables)) { }
    }

    /// <summary>The same, with pauses: in a browser nothing else happens meanwhile, and a thousand pages take seconds.</summary>
    /// <param name="pause">Called every now and then. The page can draw and listen in it.</param>
    public static async Task<Passages> OfAsync(IReadOnlyList<string> pages, Func<Task> pause, bool tables = false)
    {
        const int Longest = 25; // ms: one picture of the page may be left out for it
        var (made, since) = (new Passages(), Environment.TickCount64);
        foreach (var _ in made.Take(pages, tables))
        {
            if (Environment.TickCount64 - since < Longest) continue;
            await pause();
            since = Environment.TickCount64;
        }
        return made;
    }

    /// <summary>Takes in one passage after the other.</summary>
    IEnumerable<Passage> Take(IReadOnlyList<string> pages, bool tables)
    {
        foreach (var passage in Of(pages, tables))
        {
            _all.Add(passage);
            Tokens += Size(passage);
            var terms = Terms(passage.Text);
            foreach (var (term, times) in terms) (_with.TryGetValue(term, out var with) ? with : _with[term] = []).Add((passage.Place, times));
            _lengths.Add(terms.Values.Sum());
            yield return passage;
        }
        if (_lengths.Count > 0) _usual = Math.Max(1, _lengths.Average());
    }

    public IReadOnlyList<Passage> All => _all;

    /// <summary>Of all of it, roughly.</summary>
    public int Tokens { get; private set; }

    static int Size(Passage passage) => Gist.Tokens(passage.Text) + 4; // with its page

    static IEnumerable<Passage> Of(IReadOnlyList<string> pages, bool tables)
    {
        var place = 0;
        for (var p = 0; p < pages.Count; p++)
        {
            var (text, page) = (new StringBuilder(), tables ? pages[p].Replace("\t", " | ") : pages[p]);
            var (titles, passed) = (tables ? Titles(page) : null, false);
            foreach (var block in Blocks(page).Append(null)) // null: the page ends
            {
                if (text.Length > 0 && (block is null || text.Length + block.Length > Usual))
                {
                    var made = text.ToString();
                    yield return new(pages.Count > 1 ? p + 1 : 0, place++, made, passed ? titles : null);
                    passed |= titles is not null && made.Contains(titles, StringComparison.Ordinal);
                    text.Clear();
                }
                if (text.Length > 0) text.Append('\n');
                text.Append(block);
            }
        }
    }

    /// <summary>The titles of the columns: the first line that fills most of them, with words. Above it there may be what the table is about. Null: it has none, or so many that they take the room of the rows.</summary>
    static string? Titles(string page)
    {
        const int Beginning = 20; // lines
        var lines = page.Split('\n', Beginning + 1).Take(Beginning).Select(l => Spaces().Replace(l, " ").Trim()).Where(l => l.Length > 0).ToList();
        if (lines.Count == 0) return null;
        var between = lines.Exists(l => l.Contains(" | ", StringComparison.Ordinal)) ? '|' : ";,".MaxBy(sign => lines[0].Count(c => c == sign));
        var rows = lines.ConvertAll(l => l.Split(between, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
        var first = rows.FindIndex(r => r.Length > 1 && r.Length * 2 > rows.Max(other => other.Length));
        return first >= 0 && lines[first].Length <= Usual && rows[first].Count(IsTitle) * 2 > rows[first].Length ? lines[first] : null;

        static bool IsTitle(string cell) => cell.Any(char.IsLetter) || cell.Length == 4 && int.TryParse(cell, out var year) && year is > 1900 and < 2100;
    }

    /// <summary>The lines of a page. One that is too long is taken apart where a sentence ends, or else between two words.</summary>
    static IEnumerable<string> Blocks(string page)
    {
        foreach (var line in page.Split('\n'))
        {
            var left = Spaces().Replace(line, " ").Trim();
            while (left.Length > Usual)
            {
                var end = Sentence().Matches(left[..Usual]).LastOrDefault(m => m.Index > Usual / 3) is { } m ? m.Index + m.Length : left.LastIndexOf(' ', Usual - 1) is > Usual / 3 and var space ? space : Usual;
                if (char.IsHighSurrogate(left[end - 1])) end--;
                yield return left[..end].Trim();
                left = left[end..].Trim();
            }
            if (left.Length > 0) yield return left;
        }
    }

    /// <summary>Those that fit best to what is asked, in the order in which they stand in the file. When none does ("What is this about?"), its beginning and some from everywhere.</summary>
    /// <param name="asked">The question first, and then what was said before it: "And how much is that?" says little alone.</param>
    /// <param name="room">For all of them, in tokens.</param>
    /// <param name="known">The places of those that the model has already.</param>
    public List<Passage> Find(IReadOnlyList<string> asked, int room, IReadOnlySet<int>? known = null)
    {
        const double K = 1.2, B = 0.75;
        var scores = new double[All.Count];
        for (var a = 0; a < asked.Count; a++)
            foreach (var term in Terms(asked[a]).Keys)
            {
                if (!_with.TryGetValue(term, out var with)) continue;
                var telling = Math.Log(1 + (All.Count - with.Count + .5) / (with.Count + .5)) * (a == 0 ? 1 : .3) * (term[0] == Beginning ? .5 : 1);
                foreach (var (i, times) in with) scores[i] += telling * times * (K + 1) / (times + K * (1 - B + B * _lengths[i] / _usual));
            }
        var best = scores.DefaultIfEmpty().Max();
        var ranked = best > 0 ? Enumerable.Range(0, All.Count).Where(i => scores[i] >= best / 4).OrderByDescending(i => scores[i]).ThenBy(i => i) : Spread(All.Count);
        var chosen = new List<Passage>();
        foreach (var i in ranked)
        {
            if (known?.Contains(i) == true) continue;
            var size = Size(All[i]) + (All[i].Titles is { } titles && !chosen.Exists(c => c.Page == All[i].Page) ? Gist.Tokens(titles) : 0);
            if (size > room) { if (chosen.Count > 0) break; continue; }
            room -= size;
            chosen.Add(All[i]);
        }
        return [.. chosen.OrderBy(p => p.Place)];
    }

    /// <summary>The first two, and then those in the middle of ever smaller parts.</summary>
    static IEnumerable<int> Spread(int count)
    {
        var given = new HashSet<int>();
        foreach (var i in new[] { 0, 1 }) if (i < count && given.Add(i)) yield return i;
        for (var parts = 2; given.Count < count; parts *= 2)
            for (var i = 1; i < parts; i += 2)
                if ((int)((long)i * count / parts) is var at && given.Add(at)) yield return at;
                else if (parts > count) for (var rest = 0; rest < count; rest++) if (given.Add(rest)) yield return rest;
    }

    const char Beginning = '~';

    /// <summary>
    /// The words of a text and how often each is there, and of longer words the beginning, too: "invoices" and "invoiced" have that in common, in most languages. Chinese and Japanese have no spaces: there two
    /// letters each are a word.
    /// </summary>
    static Dictionary<string, int> Terms(string text)
    {
        const int Enough = 5;
        var terms = new Dictionary<string, int>();
        void Add(string term) => terms[term] = terms.GetValueOrDefault(term) + 1;
        for (var i = 0; i < text.Length;)
        {
            if (!InWord(text[i])) { i++; continue; }
            var (start, dense) = (i, IsDense(text[i]));
            while (i < text.Length && InWord(text[i]) && IsDense(text[i]) == dense) i++;
            var word = text[start..i].ToLowerInvariant();
            if (dense)
            {
                if (word.Length == 1) Add(word);
                for (var two = 0; two + 1 < word.Length; two++) Add(word.Substring(two, 2));
                continue;
            }
            Add(word);
            if (word.Length > Enough) Add(Beginning + word[..Enough]);
        }
        return terms;

        static bool InWord(char c) => char.IsLetterOrDigit(c) || c >= '\u0300' && char.GetUnicodeCategory(c) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark; // the accents, and the vowels of Hindi
        static bool IsDense(char c) => c is >= '\u2E80' and <= '\u9FFF' or >= '\uF900' and <= '\uFAFF';
    }

    /// <summary>What a model is told before the question.</summary>
    /// <param name="all">Whether these are all passages of the file.</param>
    public static string Told(TextFile file, IReadOnlyList<Passage> passages, bool all)
    {
        var text = new StringBuilder($"The user has added the file \"{file.Name.Replace('"', '\'')}\"{(file.Pages.Count > 1 ? $" with {file.Pages.Count} {(file.Sheets is null ? "pages" : "sheets")}" : "")}. ");
        text.Append(all ? "This is all of it:" : "It is long. These parts of it fit best to what the user writes:");
        var page = -1;
        foreach (var passage in passages)
        {
            var begins = passage.Page != page;
            text.Append(all && !begins ? "\n" : "\n\n");
            page = passage.Page;
            if (begins && page > 0) text.Append(file.Sheets is { } sheets ? $"[Sheet \"{sheets[page - 1]}\"]\n" : $"[Page {page}]\n");
            if (begins && passage.Titles is { } titles) text.Append(titles).Append("\n...\n");
            text.Append(passage.Text);
        }
        return text.Append(all ? "\n\n[End of the file]" : "\n\n[End of these parts]").ToString();
    }

    [GeneratedRegex(@"[^\S\n]+")]
    private static partial Regex Spaces();

    /// <summary>The end of a sentence. Not after a digit, as in "on the 12. of May".</summary>
    [GeneratedRegex(@"(?<=[^\d\s])[.!?\u2026][""'\u201D\u00BB)]*\s+|[\u3002\uFF01\uFF1F]")]
    private static partial Regex Sentence();
}

/// <summary>A piece of a line, as pdf.js gives it.</summary>
/// <param name="HasEOL">A line ends with it.</param>
public sealed record PdfPiece(string? Str, bool HasEOL);

/// <summary>What a question brought from one file. It is kept with the question: a model that gets the same words again need not read all of the chat anew.</summary>
/// <param name="File">The id of the <see cref="TextFile"/>.</param>
/// <param name="Text">What the model is told.</param>
/// <param name="Places">Of the passages. Null: it got the whole file.</param>
/// <param name="Pages">On which those are. Null: the file has no pages, or all of it was read.</param>
/// <param name="Sheets">The names of those pages, when they are tables.</param>
public sealed record FileRead(string File, string Name, string Text, List<int>? Places = null, List<int>? Pages = null, List<string>? Sheets = null)
{
    /// <summary>For the user: "Read 3 parts of lease.pdf, pages 2, 7 and 8".</summary>
    public string InShort()
    {
        if (Places is null) return $"Read all of {Name}";
        var parts = $"Read {(Places.Count == 1 ? "a part" : $"{Places.Count} parts")} of {Name}";
        if (Sheets is { } sheets)
            return sheets switch
            {
                [var one] => $"{parts}, sheet {one}",
                { Count: <= 4 } => $"{parts}, sheets {string.Join(", ", sheets.SkipLast(1))} and {sheets[^1]}",
                _ => $"{parts}, from {sheets.Count} sheets",
            };
        return Pages switch
        {
            null => parts,
            [var one] => $"{parts}, page {one}",
            { Count: <= 6 } some => $"{parts}, pages {string.Join(", ", some.SkipLast(1))} and {some[^1]}",
            { } many => $"{parts}, from page {many.Min()} to {many.Max()}",
        };
    }

    /// <summary>What the model gets of the files of a chat for the next question: short ones as a whole, once, and of the others what fits to the question and is not there yet.</summary>
    /// <param name="files">In the order in which they were added.</param>
    /// <param name="asked">See <see cref="Passages.Find"/>.</param>
    /// <param name="room">For all of them, in tokens.</param>
    /// <param name="known">What the model gets with the earlier questions.</param>
    public static List<FileRead> For(IReadOnlyList<(TextFile File, Passages Text)> files, IReadOnlyList<string> asked, int room, IReadOnlyList<FileRead> known)
    {
        const int Around = 50; // the words around the passages, with the name of the file
        var (read, longer) = (new Dictionary<string, FileRead>(), new List<(TextFile File, Passages Text, HashSet<int> Known)>());
        foreach (var (file, text) in files.OrderBy(f => f.Text.Tokens))
        {
            var had = known.Where(k => k.File == file.Id).ToList();
            if (text.All.Count == 0 || had.Exists(k => k.Places is null)) continue;
            if (text.Tokens + Around <= room)
            {
                room -= text.Tokens + Around;
                read[file.Id] = new(file.Id, file.Name, Passages.Told(file, text.All, all: true));
            }
            else longer.Add((file, text, had.SelectMany(k => k.Places!).ToHashSet()));
        }
        for (var i = 0; i < longer.Count; i++)
        {
            var (file, text, places) = longer[i];
            var found = text.Find(asked, room / (longer.Count - i) - Around, places);
            if (found.Count == 0) continue;
            var pages = file.Pages.Count > 1 ? found.Select(p => p.Page).Distinct().ToList() : null;
            read[file.Id] = new(file.Id, file.Name, Passages.Told(file, found, all: false), found.ConvertAll(p => p.Place), pages, file.Sheets is { } sheets ? pages?.ConvertAll(p => sheets[p - 1]) : null);
            room -= Gist.Tokens(read[file.Id].Text);
        }
        return [.. files.Where(f => read.ContainsKey(f.File.Id)).Select(f => read[f.File.Id])];
    }
}

public static partial class PdfText
{
    /// <summary>Letters in the form they have at one place of a word, as in Arabic, or two in one, as in "fi". Nobody asks with those.</summary>
    [GeneratedRegex(@"[\uFB00-\uFDFF\uFE70-\uFEFC]+")]
    private static partial Regex Forms();

    /// <summary>The text of a page. A PDF file knows no paragraphs, only lines. A word that was divided at the end of a line is put together again.</summary>
    /// <param name="plain">Brings such forms back to plain letters, all of a page at once. .NET itself cannot in a browser: there it runs without its language tables, and gives them back as they are.</param>
    public static string Page(IEnumerable<PdfPiece> pieces, Func<string, string> plain)
    {
        var (text, divided) = (new StringBuilder(), false);
        foreach (var piece in pieces)
        {
            var next = (piece.Str ?? "").Replace("\u00AD", ""); // where a word may be divided
            if (divided && next.Length > 0)
            {
                if (char.IsLower(next[0])) text.Length -= 2; // the hyphen and the new line
                divided = false;
            }
            text.Append(next);
            if (!piece.HasEOL) continue;
            divided = text.Length > 1 && text[^1] is '-' or '\u2010' && char.IsLetter(text[^2]);
            text.Append('\n');
        }
        var (page, at) = (text.ToString().Trim(), 0);
        var forms = Forms().Matches(page);
        if (forms.Count == 0) return page;
        var letters = plain(string.Join('\n', forms.Select(m => m.Value))).Split('\n');
        return Forms().Replace(page, _ => letters[at++]);
    }
}
