using System.Globalization;

namespace BrainSpawn.Brain;

public enum ColumnKind { Words, Numbers, Days }

/// <summary>A column of a <see cref="Table"/>, and how what stands in it is written.</summary>
/// <param name="Title">What stands above it, or "Column 3". No two are the same.</param>
/// <param name="Point">What stands before the decimals of its numbers.</param>
/// <param name="MonthFirst">03/04/2026 is the 4th of March.</param>
/// <param name="Unsure">Nothing in it says whether the day or the month comes first.</param>
/// <param name="Few">All that stands in it, when that is only a few different things.</param>
public sealed record Column(string Title, ColumnKind Kind = ColumnKind.Words, char Point = '.', bool MonthFirst = false, bool Unsure = false, IReadOnlyList<string>? Few = null);

/// <summary>
/// A table of a file with all of its rows, for what a model cannot do with the parts it reads: add up a column, count, find the largest. It keeps the places of the cells in the text and not the cells, because
/// there can be half a million.
/// </summary>
public sealed class Table
{
    const int Widest = 200, Looks = 2000, FewValues = 12;

    readonly record struct Cell(int At, int Length, bool Quoted = false);

    readonly string _text;
    readonly List<Cell> _cells = [];
    readonly List<int> _rows = []; // where each begins
    readonly HashSet<int> _totals = [];

    Table(string name, string text) => (Name, _text) = (name, text);

    public string Name { get; }
    public IReadOnlyList<Column> Columns { get; private set; } = [];

    /// <summary>The rows below the titles.</summary>
    public int Count => _rows.Count;

    /// <summary>It has only what other rows add up to. Adding it, too, would count everything twice.</summary>
    public bool IsTotal(int row) => _totals.Contains(row);

    /// <summary>There was more of it in the file than is kept.</summary>
    public bool Cut { get; private init; }

    /// <summary>The tables of a file that have something to work with.</summary>
    /// <param name="pause">Called again and again. It decides when the page may draw and listen.</param>
    public static async Task<List<Table>> OfAsync(TextFile file, Func<ValueTask> pause)
    {
        var all = new List<Table>();
        if (!file.HasTables) return all;
        for (var p = 0; p < file.Pages.Count; p++)
        {
            var table = new Table(file.Sheets?[p] ?? file.Name, file.Pages[p]) { Cut = file.Cut && p == file.Pages.Count - 1 };
            await table.ReadAsync(file.Sheets is null ? null : '|', pause);
            if (table.Count > 1 && table.Columns.Count > 1) all.Add(table);
        }
        return all;
    }

    /// <summary>What stands in a cell. Empty: nothing.</summary>
    public string this[int row, int column]
    {
        get
        {
            var from = _rows[row] + column;
            if (from >= (row + 1 < _rows.Count ? _rows[row + 1] : _cells.Count)) return "";
            var cell = _cells[from];
            var text = _text.Substring(cell.At, cell.Length);
            return cell.Quoted ? text.Replace("\"\"", "\"").ReplaceLineEndings(" ").Trim() : text;
        }
    }

    int Width(int row) => (row + 1 < _rows.Count ? _rows[row + 1] : _cells.Count) - _rows[row];

    // ------------------------------------------------------------------ reading

    async Task ReadAsync(char? sign, Func<ValueTask> pause)
    {
        var at = 0;
        if (_text.StartsWith("sep=", StringComparison.OrdinalIgnoreCase) && _text.IndexOf('\n') is > 4 and var line && _text[4..line].Trim() is [var said]) (sign, at) = (said, line + 1); // Excel's own way to say it
        var between = sign ?? Between(_text);
        while (at < _text.Length)
        {
            var begin = _cells.Count;
            at = sign == '|' ? Row(at) : Row(at, between);
            while (_cells.Count > begin && _cells[^1].Length == 0) _cells.RemoveAt(_cells.Count - 1);
            if (_cells.Count - begin > Widest) _cells.RemoveRange(begin + Widest, _cells.Count - begin - Widest);
            if (_cells.Count > begin) _rows.Add(begin);
            await pause();
        }
        var titles = Titles();
        var names = titles < 0 ? [] : Enumerable.Range(0, Width(titles)).Select(c => this[titles, c]).ToList();
        if (titles >= 0) _rows.RemoveRange(0, titles + 1);
        var width = Enumerable.Range(0, Count).Select(Width).Append(names.Count).Max();
        var made = new List<Column>();
        for (var c = 0; c < width; c++)
        {
            var name = c < names.Count && names[c].Length > 0 ? names[c].Length > 60 ? names[c][..60] : names[c] : $"Column {c + 1}";
            var unique = name;
            for (var n = 2; made.Exists(m => m.Title.Equals(unique, StringComparison.OrdinalIgnoreCase)); n++) unique = $"{name} ({n})";
            made.Add(Look(unique, c));
            await pause();
        }
        Columns = made;
        await FindTotalsAsync(pause);
        for (var c = 0; c < width; c++) if (made[c].Kind == ColumnKind.Words) made[c] = made[c] with { Few = await FewAsync(c, pause) };
    }

    /// <summary>All that stands in a column, the most frequent first. Null: that is a lot, or everything is there only once.</summary>
    async Task<IReadOnlyList<string>?> FewAsync(int column, Func<ValueTask> pause)
    {
        var (values, filled) = (new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase), 0);
        for (var r = 0; r < Count; r++)
        {
            if ((r & 63) == 0) await pause();
            if (IsTotal(r) || this[r, column] is not { Length: > 0 } cell) continue;
            values[cell] = values.GetValueOrDefault(cell) + 1;
            filled++;
            if (values.Count > FewValues || cell.Length > 40) return null;
        }
        return filled > values.Count ? [.. values.OrderByDescending(v => v.Value).Select(v => v.Key)] : null;
    }

    readonly Dictionary<int, IReadOnlyCollection<string>?> _values = [];
    const int MostValues = 20_000;

    /// <summary>All different things that stand in a column. Null: there are too many to go through them with every question.</summary>
    public async Task<IReadOnlyCollection<string>?> ValuesAsync(int column, Func<ValueTask> pause)
    {
        if (_values.TryGetValue(column, out var known)) return known;
        var values = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var r = 0; r < Count && values.Count <= MostValues; r++)
        {
            if ((r & 63) == 0) await pause();
            if (!IsTotal(r) && this[r, column] is { Length: > 0 } cell) values.Add(cell);
        }
        return _values[column] = values.Count > MostValues ? null : values;
    }

    /// <summary>A row of a sheet: see <see cref="SheetText"/>.</summary>
    int Row(int at)
    {
        const string Sign = " | ";
        var end = _text.IndexOf('\n', at);
        if (end < 0) end = _text.Length;
        for (var from = at; ;)
        {
            var next = _text.IndexOf(Sign, from, end - from, StringComparison.Ordinal);
            Add(from, next < 0 ? end : next);
            if (next < 0) return end + 1;
            from = next + Sign.Length;
        }
    }

    /// <summary>A row of a CSV file. Between quotation marks there can be everything, also the end of a line.</summary>
    int Row(int at, char between)
    {
        while (true)
        {
            while (at < _text.Length && _text[at] == ' ') at++;
            if (at < _text.Length && _text[at] == '"')
            {
                var from = ++at;
                while (at < _text.Length && !(_text[at] == '"' && (at + 1 == _text.Length || _text[at + 1] != '"'))) at += _text[at] == '"' ? 2 : 1;
                at = Math.Min(at, _text.Length);
                _cells.Add(new(from, at - from, true));
                while (at < _text.Length && _text[at] != between && _text[at] != '\n') at++;
            }
            else
            {
                var from = at;
                while (at < _text.Length && _text[at] != between && _text[at] != '\n') at++;
                Add(from, at);
            }
            if (at >= _text.Length || _text[at] == '\n') return at + 1;
            at++;
        }
    }

    void Add(int from, int to)
    {
        while (from < to && char.IsWhiteSpace(_text[from])) from++;
        while (to > from && char.IsWhiteSpace(_text[to - 1])) to--;
        _cells.Add(new(from, to - from));
    }

    /// <summary>What stands between the cells: the sign that is in most of the first lines equally often.</summary>
    static char Between(string text)
    {
        var lines = text.Split('\n', 21).Take(20).Where(l => l.Trim().Length > 0).ToList();
        return "\t;,|".MaxBy(sign =>
        {
            var often = lines.ConvertAll(l => Count(l, sign));
            return often.Where(n => n > 0).GroupBy(n => n).Select(g => g.Count() * 1000 + g.Key).DefaultIfEmpty().Max();
        });

        static int Count(string line, char sign)
        {
            var (count, quoted) = (0, false);
            foreach (var c in line) if (c == '"') quoted = !quoted; else if (c == sign && !quoted) count++;
            return count;
        }
    }

    /// <summary>The first row that fills most of the columns, with words. Above it there may be what the table is about. -1: there are no titles.</summary>
    int Titles()
    {
        var first = Enumerable.Range(0, Math.Min(Count, 20)).ToList();
        if (first.Count == 0) return -1;
        int Filled(int row) => Enumerable.Range(0, Width(row)).Count(c => this[row, c].Length > 0);
        var most = first.Max(Filled);
        var row = first.FindIndex(r => Filled(r) is > 1 and var n && n * 2 > most);
        return row >= 0 && Enumerable.Range(0, Width(row)).Count(c => IsTitle(this[row, c])) * 2 > Filled(row) ? row : -1;

        static bool IsTitle(string cell) => cell.Any(char.IsLetter) && !Written.TryDay(cell, false, out _) && !Written.TryNumber(cell, '.', out _, out _, out _) && !Written.TryNumber(cell, ',', out _, out _, out _) || cell.Length == 4 && int.TryParse(cell, NumberStyles.None, CultureInfo.InvariantCulture, out var year) && year is > 1900 and < 2100;
    }

    /// <summary>Finds out how a column is written, from rows everywhere in it.</summary>
    Column Look(string title, int column)
    {
        var (filled, numbers, days, times, dayFirst, monthFirst, dots, commas) = (0, 0, 0, 0, 0, 0, 0, 0);
        var both = false;
        var units = new HashSet<string>();
        var step = Math.Max(1, Count / Looks);
        for (var r = 0; r < Count; r += step)
        {
            var cell = this[r, column];
            if (cell.Length == 0) continue;
            filled++;
            if (Written.TryNumber(cell, '.', out _, out var unit, out _) || Written.TryNumber(cell, ',', out _, out unit, out _))
            {
                numbers++;
                units.Add(unit);
                var point = Written.PointOf(cell);
                if (point == '.') dots++; else if (point == ',') commas++;
            }
            else if (Written.TryTime(cell, out _)) times++;
            else if (Written.TryDay(cell, false, out _) || Written.TryDay(cell, true, out _))
            {
                days++;
                if (!Written.TryDay(cell, true, out var one)) dayFirst++;
                else if (!Written.TryDay(cell, false, out var other)) monthFirst++;
                else both |= one != other; // not with 2026-12-25 or 05/05/2026
            }
        }
        const double Most = .8;
        if (filled > 0 && (numbers >= filled * Most && units.Count <= 8 || times >= filled * Most))
            return new(title, ColumnKind.Numbers, commas > dots || commas == dots && IsWrittenWithComma() ? ',' : '.');
        if (filled == 0 || days < filled * Most) return new(title);
        var unsure = both && dayFirst == 0 && monthFirst == 0;
        return new(title, ColumnKind.Days, MonthFirst: monthFirst > dayFirst || unsure, Unsure: unsure);

        // 1,234 alone can be both. Where a semicolon stands between the cells, the comma is taken for the decimals.
        bool IsWrittenWithComma() => _cells.Count > 1 && _text.AsSpan(0, Math.Min(_text.Length, 2000)).Count(';') > Math.Max(2, _text.AsSpan(0, Math.Min(_text.Length, 2000)).Count('\n') / 2);
    }

    // ------------------------------------------------------------------ totals

    static readonly string[] Sums = ["total", "totals", "grand total", "subtotal", "sub-total", "sum", "summe", "gesamt", "gesamtsumme", "zwischensumme", "somme", "sous-total", "totale", "suma", "totaal", "razem", "celkem", "итого", "всего", "合计", "总计", "合計"];

    /// <summary>
    /// A row is a total when a number in it is what the rows above add up to, and it says so or is the last one with little else in it. The word alone is not enough: a product can have it in its name.
    /// </summary>
    async Task FindTotalsAsync(Func<ValueTask> pause)
    {
        var columns = Enumerable.Range(0, Columns.Count).Where(c => Columns[c].Kind == ColumnKind.Numbers).ToList();
        if (columns.Count == 0 || Count < 3) return;
        var (all, since, rows) = (new decimal[columns.Count], new decimal[columns.Count], 0);
        var usual = Enumerable.Range(0, Math.Min(Count, 50)).Average(r => Enumerable.Range(0, Width(r)).Count(c => this[r, c].Length > 0));
        for (var r = 0; r < Count; r++)
        {
            await pause();
            var named = Enumerable.Range(0, Math.Min(Width(r), 6)).Any(c => Array.Exists(Sums, s => this[r, c].TrimEnd(':', ' ').Equals(s, StringComparison.OrdinalIgnoreCase) || this[r, c].StartsWith(s + " ", StringComparison.OrdinalIgnoreCase)));
            var last = r == Count - 1 && Enumerable.Range(0, Width(r)).Count(c => this[r, c].Length > 0) * 3 < usual * 2;
            var adds = false;
            var values = new decimal[columns.Count];
            for (var i = 0; i < columns.Count; i++)
            {
                if (!Number(r, columns[i], out values[i], out _, out var decimals)) continue;
                var near = (rows + 1) * .5m; // each row can have been rounded
                for (var d = 0; d < decimals; d++) near /= 10;
                adds |= rows > 1 && values[i] != 0 && (named || last) && (Math.Abs(values[i] - all[i]) <= near && all[i] != 0 || Math.Abs(values[i] - since[i]) <= near && since[i] != 0);
            }
            if (adds)
            {
                _totals.Add(r);
                Array.Clear(since);
                continue;
            }
            rows++;
            for (var i = 0; i < columns.Count; i++)
                try { (all[i], since[i]) = (all[i] + values[i], since[i] + values[i]); }
                catch (OverflowException) { return; }
        }
    }

    // ------------------------------------------------------------------ what a cell means

    /// <param name="unit">What it is counted in, "€" or "kg" for example. ":" for hours and minutes, whose value is in seconds.</param>
    public bool Number(int row, int column, out decimal value, out string unit, out int decimals)
    {
        var cell = this[row, column];
        if (Written.TryNumber(cell, Columns[column].Point, out value, out unit, out decimals)) return true;
        (unit, decimals) = (":", 0);
        return Written.TryTime(cell, out value);
    }

    public bool Day(int row, int column, out DateTime day) => Written.TryDay(this[row, column], Columns[column].MonthFirst, out day);
}

/// <summary>Numbers and days as people write them.</summary>
public static class Written
{
    /// <param name="point">What stands before the decimals.</param>
    /// <param name="unit">What stands before or after the number: a currency, %, kg.</param>
    public static bool TryNumber(ReadOnlySpan<char> text, char point, out decimal value, out string unit, out int decimals)
    {
        (value, unit, decimals) = (0, "", 0);
        text = text.Trim();
        if (text.Length is 0 or > 60) return false;
        var negative = text[0] == '(' && text[^1] == ')'; // as accountants write it
        if (negative) text = text[1..^1].Trim();
        var from = 0;
        while (from < text.Length && !char.IsAsciiDigit(text[from])) from++;
        if (from == text.Length) return false;
        var before = text[..from].Trim();
        if (from > 0 && text[from - 1] == point && (from == 1 || !char.IsLetterOrDigit(text[from - 2]))) before = text[..--from].Trim(); // .5
        if (before.Length > 0 && before[^1] is '-' or '\u2212' or '+') { negative |= before[^1] != '+'; before = before[..^1].Trim(); }
        else if (before.Length > 0 && before[0] is '-' or '\u2212') { negative = true; before = before[1..].Trim(); }
        if (before.Length > 0 && !IsCurrency(before)) return false;

        Span<char> digits = stackalloc char[60];
        var (length, group, grouped, at, whole) = (0, 0, false, from, 0);
        var decimalsBegan = false;
        for (; at < text.Length; at++)
        {
            var c = text[at];
            if (char.IsAsciiDigit(c)) { digits[length++] = c; group++; if (decimalsBegan) decimals++; else whole++; continue; }
            if (at + 1 >= text.Length || !char.IsAsciiDigit(text[at + 1])) break;
            if (c == point)
            {
                if (decimalsBegan || grouped && group != 3) return false;
                decimalsBegan = true;
                digits[length++] = '.';
                continue;
            }
            if (c is not ('.' or ',' or '\'' or '\u2019' or ' ' or '\u00A0' or '\u202F')) break;
            if (decimalsBegan || group > 3 || grouped && group < 2 || whole == 0) return false; // 12,34,567 is written so in India
            (grouped, group) = (true, 0);
        }
        if (grouped && !decimalsBegan && group != 3) return false;
        if (whole > 1 && digits[0] == '0') return false; // a code: 01234
        var after = text[at..].Trim();
        if (after.Length > 0 && after[0] is 'e' or 'E' && after.Length > 1 && int.TryParse(after[1..], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var power))
        {
            if (Math.Abs(power) > 20 || !double.TryParse(digits[..length], NumberStyles.Float, CultureInfo.InvariantCulture, out var large)) return false;
            try { value = (decimal)(large * Math.Pow(10, power)); } catch (OverflowException) { return false; }
            decimals = value.Scale;
            after = default;
        }
        else if (!decimal.TryParse(digits[..length], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value)) return false;
        if (after is "-") { negative = true; after = default; }
        if (after.Length > 12 || before.Length > 0 && after.Length > 0) return false;
        if (after is ".") after = default;
        foreach (var c in after) if (char.IsAsciiDigit(c) || c == ':') return false;
        if (negative) value = -value;
        unit = (before.Length > 0 ? before : after).ToString();
        return true;
    }

    static readonly HashSet<string> Currencies = ["EUR", "USD", "GBP", "CHF", "JPY", "CNY", "SEK", "NOK", "DKK", "PLN", "CZK", "HUF", "RON", "BGN", "INR", "AUD", "CAD", "NZD", "BRL", "MXN", "ZAR", "TRY", "KRW", "RUB", "UAH", "SGD", "HKD", "ILS", "THB", "AED", "SAR"];

    static bool IsCurrency(ReadOnlySpan<char> text)
    {
        if (text.Length > 4) return false;
        if (text is "Fr." or "kr" or "Kr" or "kr." or "Rs" or "Rs." or "zł" or "R$" or "US$") return true;
        if (Currencies.Contains(text.ToString())) return true; // not just any three letters: SKU 123 is no amount
        foreach (var c in text) if (char.GetUnicodeCategory(c) != UnicodeCategory.CurrencySymbol) return false;
        return true;
    }

    /// <summary>What stands before the decimals of this number, as far as it says so itself. 1,234 does not: that can be both. Null then.</summary>
    public static char? PointOf(ReadOnlySpan<char> text)
    {
        var (dot, comma) = (text.LastIndexOf('.'), text.LastIndexOf(','));
        if (dot >= 0 && !Around(text, dot)) dot = -1; // "Fr. 5"
        if (comma >= 0 && !Around(text, comma)) comma = -1;
        if (dot < 0 && comma < 0) return null;
        if (dot >= 0 && comma >= 0) return dot > comma ? '.' : ',';
        var (sign, other, at) = dot >= 0 ? ('.', ',', dot) : (',', '.', comma);
        if (text[..at].Contains(sign)) return other; // twice: it parts the thousands
        var (after, before) = (0, 0);
        while (at + 1 + after < text.Length && char.IsAsciiDigit(text[at + 1 + after])) after++;
        while (at - 1 - before >= 0 && char.IsAsciiDigit(text[at - 1 - before])) before++;
        return after != 3 || before is 0 or > 3 || text[at - before] == '0' ? sign : null;

        static bool Around(ReadOnlySpan<char> text, int at) => at + 1 < text.Length && char.IsAsciiDigit(text[at + 1]);
    }

    /// <summary>7:30 or 1234:30:00, in seconds.</summary>
    public static bool TryTime(ReadOnlySpan<char> text, out decimal seconds)
    {
        seconds = 0;
        text = text.Trim();
        var negative = text.Length > 0 && text[0] is '-' or '\u2212';
        if (negative) text = text[1..];
        var first = text.IndexOf(':');
        if (first is < 1 or > 6) return false;
        var rest = text[(first + 1)..];
        if (rest.Length is not (2 or 5) || rest.Length == 5 && rest[2] != ':') return false;
        if (!int.TryParse(text[..first], NumberStyles.None, CultureInfo.InvariantCulture, out var hours) || !int.TryParse(rest[..2], NumberStyles.None, CultureInfo.InvariantCulture, out var minutes) || minutes > 59) return false;
        var s = 0;
        if (rest.Length == 5 && (!int.TryParse(rest[3..], NumberStyles.None, CultureInfo.InvariantCulture, out s) || s > 59)) return false;
        seconds = (hours * 3600L + minutes * 60 + s) * (negative ? -1 : 1);
        return true;
    }

    static readonly string[] Months = ["jan", "feb", "mar", "apr", "may", "jun", "jul", "aug", "sep", "oct", "nov", "dec"];

    /// <summary>1 to 12 for an English name of a month, also a short one. 0: it is none.</summary>
    public static int Month(ReadOnlySpan<char> word)
    {
        word = word.TrimEnd('.');
        if (word.Length < 3) return 0;
        for (var m = 0; m < 12; m++)
            if (word.StartsWith(Months[m], StringComparison.OrdinalIgnoreCase) && (word.Length == 3 || word is "Sept" or "sept" || CultureInfo.InvariantCulture.DateTimeFormat.GetMonthName(m + 1).Equals(word.ToString(), StringComparison.OrdinalIgnoreCase))) return m + 1;
        return 0;
    }

    /// <summary>2026-12-25, 25.12.2026, 12/25/2026, 25 Dec 2026 or Dec 25, 2026, each also with a time.</summary>
    public static bool TryDay(ReadOnlySpan<char> text, bool monthFirst, out DateTime day)
    {
        day = default;
        text = text.Trim();
        if (text.Length is < 6 or > 40) return false;
        Span<int> numbers = stackalloc int[3];
        var (count, at, named, dots, year) = (0, 0, -1, false, -1);
        while (at < text.Length && count < 3)
        {
            var from = at;
            if (char.IsAsciiDigit(text[at]))
            {
                while (at < text.Length && char.IsAsciiDigit(text[at])) at++;
                if (at - from is not (1 or 2 or 4)) return false;
                if (at - from == 4) { if (year >= 0) return false; year = count; }
                numbers[count++] = int.Parse(text[from..at], NumberStyles.None, CultureInfo.InvariantCulture);
            }
            else if (char.IsLetter(text[at]))
            {
                while (at < text.Length && char.IsLetter(text[at])) at++;
                if (named >= 0 || Month(text[from..at]) is not (> 0 and var month)) return false;
                named = count;
                numbers[count++] = month;
            }
            else return false;
            if (count == 3) break;
            var sign = at;
            while (at < text.Length && text[at] is '.' or '/' or '-' or ' ' or ',') at++;
            if (at == sign || at - sign > 2) return false;
            dots |= text[sign] == '.' && named < 0;
        }
        if (count < 3) return false;
        if (at < text.Length)
        {
            if (text[at] is not (' ' or 'T' or ',')) return false;
            var time = text[(at + 1)..].Trim();
            if (time.IndexOf(':') is < 1 or > 2 || !TimeOnly.TryParse(time.TrimEnd('Z'), CultureInfo.InvariantCulture, out var clock)) return false;
            day = day.Add(clock.ToTimeSpan());
        }
        int y, m, d;
        if (named == 0) (m, d, y) = (numbers[0], numbers[1], numbers[2]);
        else if (named == 1) (d, m, y) = year == 0 ? (numbers[2], numbers[1], numbers[0]) : (numbers[0], numbers[1], numbers[2]);
        else if (named == 2) return false;
        else if (year == 0) (y, m, d) = (numbers[0], numbers[1], numbers[2]);
        else (d, m, y) = monthFirst && !dots ? (numbers[1], numbers[0], numbers[2]) : (numbers[0], numbers[1], numbers[2]);
        if (year < 0) y += y < 70 ? 2000 : 1900;
        if (y is < 1000 or > 9999 || m is < 1 or > 12 || d < 1 || d > DateTime.DaysInMonth(y, m)) return false;
        day = new DateTime(y, m, d).Add(day.TimeOfDay);
        return true;
    }

    /// <summary>A number for a model: 12345.6, which nobody can read wrong.</summary>
    /// <param name="decimals">As many always: 12.50 € and not 12.5 €.</param>
    /// <param name="more">So many more if there are, for an average.</param>
    public static string Show(decimal value, string unit, int decimals, int more = 0)
    {
        if (unit == ":")
        {
            var seconds = (long)Math.Round(Math.Abs(value));
            return $"{(value < 0 ? "-" : "")}{seconds / 3600}:{seconds / 60 % 60:00}{(seconds % 60 > 0 ? $":{seconds % 60:00}" : "")}";
        }
        decimals = Math.Min(decimals, 10);
        var text = Math.Round(value, decimals + more, MidpointRounding.AwayFromZero).ToString("0." + new string('0', decimals) + new string('#', more), CultureInfo.InvariantCulture);
        return unit.Length == 0 ? text : unit == "%" ? text + "%" : $"{text} {unit}";
    }
}
