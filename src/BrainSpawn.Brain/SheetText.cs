using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace BrainSpawn.Brain;

/// <summary>
/// The tables of an Excel or OpenDocument file, each a page: a line for a row, with " | " between the cells, and what they show, not how it is worked out. Sheets without anything in them are left out, and so
/// are those that are hidden: an answer from a place that the user does not see would only puzzle them.
/// </summary>
public sealed partial class SheetText
{
    const string Book = "xl/workbook.xml", Links = "xl/_rels/workbook.xml.rels";

    public List<string> Names { get; } = [];
    public List<string> Pages { get; } = [];

    /// <summary>There was more than fits.</summary>
    public bool Cut { get; private set; }

    int _letters;

    public static bool IsExcel(IReadOnlyCollection<string> names) => names.Contains(Book);

    void Keep(string name, string page)
    {
        if (page.Length == 0) return;
        Names.Add(name);
        Pages.Add(page);
        _letters += page.Length;
    }

    /// <summary>For content.xml of an OpenDocument file with tables. Call <see cref="End"/> after it.</summary>
    public OfficeXml OpenDocument() => _open = new Ods(this);
    Ods? _open;

    /// <summary>What was read until now of a table that did not come to its end.</summary>
    public void End()
    {
        if (_open is not { Stopped: true } open) return;
        Cut = true;
        open.EndTable();
    }

    /// <summary>What is to be read of an Excel file, one after the other: what comes next depends on what was in the one before.</summary>
    /// <param name="names">What is in the ZIP file.</param>
    /// <returns>The part, where it goes, and how many characters at most.</returns>
    public IEnumerable<(string Part, OfficeXml Into, int Most)> Excel(IReadOnlyCollection<string> names)
    {
        const int Lists = TextFile.Longest * 2; // the words of all sheets, those that are left out, too
        var (book, links, styles, words) = (new BookXml(), new LinksXml(), new StylesXml(), new WordsXml());
        yield return (Book, book, Lists);
        if (names.Contains(Links)) yield return (Links, links, Lists);
        if (Named("/styles") is { } look) yield return (look, styles, Lists);
        if (Named("/sharedStrings") is { } list) yield return (list, words, Lists);
        foreach (var (name, id) in book.Sheets)
        {
            if (!links.All.TryGetValue(id, out var link) || !link.Kind.EndsWith("/worksheet", StringComparison.Ordinal) || !names.Contains(link.Part)) continue; // a chart
            if (_letters >= TextFile.Longest) { Cut = true; yield break; }
            var sheet = new SheetXml(styles, words, book.From1904);
            yield return (link.Part, sheet, TextFile.Longest - _letters);
            Keep(name, sheet.End());
            if (!(Cut = sheet.Stopped || sheet.Lacks)) continue;
            yield break;
        }

        string? Named(string kind) => links.All.Values.FirstOrDefault(l => l.Kind.EndsWith(kind, StringComparison.Ordinal) && names.Contains(l.Part)).Part;
    }

    // ------------------------------------------------------------------ what both have

    /// <summary>Tables, row by row.</summary>
    abstract class Rows : OfficeXml
    {
        const int Gap = 100; // columns without anything between two that have something

        readonly StringBuilder _rows = new();
        readonly List<string> _row = [];
        int _inRow, _done;

        /// <summary>The first column that has something: tables often stand in the middle of a sheet.</summary>
        protected int First { get; set; } = int.MaxValue;

        public override int Length => _done + _rows.Length + _inRow;

        /// <param name="column">From 0.</param>
        protected void Put(int column, string text)
        {
            text = Blank().Replace(text, " ").Trim().Replace('|', '\u00A6'); // a row stays one line, and the sign between the cells stands nowhere else
            if (text.Length == 0) return;
            First = Math.Min(First, column);
            for (var skip = Math.Min(column - First - _row.Count, Gap); skip > 0; skip--) _row.Add("");
            _row.Add(text);
            _inRow += text.Length + 3;
        }

        protected void EndRow(int times = 1)
        {
            if (_row.Count == 0) return;
            var row = string.Join(" | ", _row);
            for (; times > 0 && _rows.Length < TextFile.Longest; times--) _rows.Append(row).Append('\n');
            _row.Clear();
            _inRow = 0;
        }

        public string End()
        {
            EndRow();
            var page = _rows.ToString().TrimEnd();
            _done += page.Length;
            _rows.Clear();
            First = int.MaxValue;
            return page;
        }
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Blank();

    static int Number(string? text, int otherwise) => int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : otherwise;

    // ------------------------------------------------------------------ Excel

    sealed class BookXml : OfficeXml
    {
        public List<(string Name, string Id)> Sheets { get; } = [];
        public bool From1904 { get; private set; }
        public override int Length => 0;
        protected override bool Takes => false;
        protected override void Text(string text) { }

        protected override void Mark(ReadOnlySpan<char> name, ReadOnlySpan<char> mark, bool closes, bool empty)
        {
            if (closes) return;
            if (Local(name) is "sheet" && Value(mark, "state") is null or "visible" && Value(mark, "id") is { } id) Sheets.Add((Value(mark, "name") ?? "", id));
            else if (Local(name) is "workbookPr") From1904 = Value(mark, "date1904") is "1" or "true";
        }
    }

    /// <summary>Where the parts are: a program may call them as it likes.</summary>
    sealed class LinksXml : OfficeXml
    {
        public Dictionary<string, (string Part, string Kind)> All { get; } = [];
        public override int Length => 0;
        protected override bool Takes => false;
        protected override void Text(string text) { }

        protected override void Mark(ReadOnlySpan<char> name, ReadOnlySpan<char> mark, bool closes, bool empty)
        {
            if (closes || Local(name) is not "Relationship" || Value(mark, "Id") is not { } id || Value(mark, "Target") is not { } target) return;
            if (Uri.TryCreate(new Uri("http://file/xl/"), target, out var part)) All[id] = (Uri.UnescapeDataString(part.AbsolutePath)[1..], Value(mark, "Type") ?? "");
        }
    }

    sealed class StylesXml : OfficeXml
    {
        readonly Dictionary<int, string> _codes = [];
        readonly List<int> _cells = [];
        readonly Dictionary<int, NumberFormat> _formats = [];
        bool _inCodes, _inCells;

        public override int Length => 0;
        protected override bool Takes => false;
        protected override void Text(string text) { }

        protected override void Mark(ReadOnlySpan<char> name, ReadOnlySpan<char> mark, bool closes, bool empty)
        {
            switch (Local(name))
            {
                case "numFmts": _inCodes = !closes && !empty; break;
                case "cellXfs": _inCells = !closes && !empty; break;
                case "numFmt" when _inCodes && !closes: if (Value(mark, "formatCode") is { } code) _codes[Number(Value(mark, "numFmtId"), -1)] = code; break;
                case "xf" when _inCells && !closes: _cells.Add(Number(Value(mark, "numFmtId"), 0)); break;
            }
        }

        public NumberFormat Of(int style)
        {
            var id = style >= 0 && style < _cells.Count ? _cells[style] : 0;
            return _formats.TryGetValue(id, out var format) ? format : _formats[id] = NumberFormat.Of(id, _codes.GetValueOrDefault(id));
        }
    }

    /// <summary>All words of all sheets stand in one list, and the cells have their numbers.</summary>
    sealed class WordsXml : OfficeXml
    {
        readonly StringBuilder _text = new();
        bool _in, _spoken;
        int _done;

        public List<string> All { get; } = [];
        public override int Length => _done;
        protected override bool Takes => _in && !_spoken;
        protected override void Text(string text) => _text.Append(text);

        protected override void Mark(ReadOnlySpan<char> name, ReadOnlySpan<char> mark, bool closes, bool empty)
        {
            switch (Local(name))
            {
                case "t": _in = !closes && !empty; break;
                case "rPh": _spoken = !closes && !empty; break; // how Japanese is pronounced
                case "si" when closes || empty:
                    All.Add(Written(_text.ToString()));
                    _done += _text.Length;
                    _text.Clear();
                    break;
            }
        }
    }

    /// <summary>Signs that XML does not allow are written by their number.</summary>
    static string Written(string text) => text.Contains("_x", StringComparison.Ordinal) ? Sign().Replace(text, m => ((char)int.Parse(m.Groups[1].ValueSpan, NumberStyles.HexNumber, CultureInfo.InvariantCulture)).ToString()) : text;

    [GeneratedRegex("_x([0-9A-Fa-f]{4})_")]
    private static partial Regex Sign();

    sealed class SheetXml(StylesXml styles, WordsXml words, bool from1904) : Rows
    {
        readonly StringBuilder _value = new();
        bool _inCell, _taking, _spoken;
        int _column = -1, _style;
        string? _type;

        /// <summary>A word is missing: the list was too long. What comes after it would have holes.</summary>
        public bool Lacks { get; private set; }

        protected override bool Takes => _taking && !_spoken && !Lacks;
        protected override void Text(string text) => _value.Append(text);

        protected override void Mark(ReadOnlySpan<char> name, ReadOnlySpan<char> mark, bool closes, bool empty)
        {
            if (Lacks) return;
            switch (Local(name))
            {
                case "dimension" when !closes: if (Value(mark, "ref") is { } all) First = Math.Min(First, Column(all) is >= 0 and var first ? first : int.MaxValue); break;
                case "row":
                    if (closes) EndRow();
                    _column = -1;
                    break;
                case "c" when !closes:
                    _column = Value(mark, "r") is { } at && Column(at) is >= 0 and var column ? column : _column + 1;
                    (_type, _style, _inCell, _taking) = (Value(mark, "t"), Number(Value(mark, "s"), 0), !empty, false);
                    _value.Clear();
                    break;
                case "c" when _inCell:
                    (_inCell, _taking) = (false, false);
                    if (_value.Length > 0) Put(_column, Shown(_value.ToString()));
                    break;
                case "v" or "t" when _inCell: _taking = !closes && !empty; break; // what was worked out, or words that stand in the cell itself. How it is worked out is in "f".
                case "rPh": _spoken = !closes && !empty; break;
            }
        }

        string Shown(string value)
        {
            switch (_type)
            {
                case "s":
                    if (Number(value.Trim(), -1) is >= 0 and var i && i < words.All.Count) return words.All[i];
                    Lacks = true;
                    return "";
                case "b": return value.Trim() == "1" ? "TRUE" : "FALSE";
                case "str" or "inlineStr" or "e": return Written(value);
                case "d": return value.Replace('T', ' ');
                default: return styles.Of(_style).Show(value.Trim(), from1904);
            }
        }

        /// <summary>From 0: "C7" is 2.</summary>
        static int Column(string cell)
        {
            var column = 0;
            foreach (var c in cell)
            {
                if (c == '$') continue;
                if (!char.IsAsciiLetter(c)) break;
                column = column * 26 + (c & 31);
                if (column > 100_000) return -1;
            }
            return column - 1;
        }
    }

    // ------------------------------------------------------------------ OpenDocument

    sealed class Ods(SheetText into) : Rows
    {
        const int Most = 1024; // cells with the same in them, side by side

        readonly StringBuilder _value = new();
        readonly HashSet<string> _unseen = []; // looks of sheets that are hidden
        bool _inTable, _inRow, _inCell;
        int _paragraphs, _hidden, _column, _cells, _rows;
        string? _name, _date, _look;

        protected override bool Takes => _paragraphs > 0 && _inCell && _hidden == 0;
        protected override void Text(string text) => _value.Append(text);

        public void EndTable()
        {
            var page = End();
            if (_name is not null) into.Keep(_name, page);
            _name = null;
        }

        protected override void Mark(ReadOnlySpan<char> name, ReadOnlySpan<char> mark, bool closes, bool empty)
        {
            switch (name)
            {
                case "style:style" when !closes: _look = Value(mark, "name"); break;
                case "style:table-properties" when !closes: if (_look is not null && Value(mark, "display") == "false") _unseen.Add(_look); break;
                case "table:table" when !closes && !empty: (_inTable, _name) = (true, Value(mark, "style-name") is { } look && _unseen.Contains(look) ? null : Value(mark, "name") ?? ""); break;
                case "table:table" when closes:
                    EndTable();
                    _inTable = false;
                    break;
                case "table:table-row" when !closes: (_inRow, _column, _rows) = (_inTable && !empty, 0, Number(Value(mark, "number-rows-repeated"), 1)); break;
                case "table:table-row":
                    EndRow(_rows);
                    _inRow = false;
                    break;
                case "table:table-cell" or "table:covered-table-cell" when _inRow && !closes:
                    (_cells, _date, _inCell) = (Number(Value(mark, "number-columns-repeated"), 1), Value(mark, "date-value"), !empty);
                    _value.Clear();
                    if (empty) _column += _cells;
                    break;
                case "table:table-cell" or "table:covered-table-cell" when _inCell && closes:
                    var text = _date?.Replace('T', ' ') ?? _value.ToString(); // as 2026-12-25: what the cell shows depends on the country
                    for (var i = 0; i < Math.Min(_cells, Most); i++) Put(_column + i, text);
                    _column += _cells;
                    (_inCell, _paragraphs) = (false, 0);
                    break;
                case "text:p" when _inCell:
                    _paragraphs = Math.Max(0, _paragraphs + (closes ? -1 : empty ? 0 : 1));
                    if (closes) _value.Append(' ');
                    break;
                case "text:s" or "text:tab" or "text:line-break": if (Takes) _value.Append(' '); break;
                case "office:annotation": _hidden = Math.Max(0, _hidden + (closes ? -1 : empty ? 0 : 1)); break;
            }
        }
    }
}
