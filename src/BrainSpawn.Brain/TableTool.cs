using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using SpawnDev.AI;

namespace BrainSpawn.Brain;

/// <summary>
/// Works something out from a whole table that the user has added to a chat. A model reads only parts of a long one, and it adds up badly what it does read. It comes with the file, in every chat and also without
/// an assistant: it reads what the user has put there for that, and changes nothing.
/// </summary>
public static partial class TableTool
{
    public const string Name = "query_table";
    const int MostGroups = 40, MostRows = 20, MostTables = 12, Letters = 1600;

    const string Asks = """ "operation":{"type":"string","enum":["sum","average","median","largest","smallest","count","rows","different values"]},"column":{"type":"string","description":"The column with the numbers or values to work with"},"where":{"type":"string","description":"Only these rows, for example: City = Rome and Price > 100. Also !=, <, contains. Leave it out for all rows"},"group_by":{"type":"string","description":"A column: the answer for each of its values, to find out which one has the most or the least altogether. With dates also: weekday of ..., month of ..., year of ..."}},"required":["operation"]""";

    /// <summary>The tool for these tables. What it says of itself names their columns: small models make some up otherwise. Null: there are no tables.</summary>
    /// <param name="programs">The model can also run programs over them (<see cref="CodeTool"/>). Without a word about it, it takes this tool for what this one cannot do, and makes up the rest (Qwen3 1.7B, 2027-01-01).</param>
    public static ToolInfo? For(IReadOnlyList<Table> tables, bool programs = false)
    {
        if (tables.Count == 0) return null;
        var about = new StringBuilder("It knows all rows. You see only a few of them, so call it for every question about how many, how much, the most, the least, an average or a list. ");
        foreach (var table in tables.Take(MostTables))
        {
            about.Append($"Table \"{table.Name.Replace('"', '\'')}\" has {table.Count - Totals(table)} rows and the columns ");
            var room = Letters / Math.Min(tables.Count, MostTables);
            var named = 0;
            foreach (var column in table.Columns)
            {
                var text = column.Title.Replace('"', '\'') + (column.Few is { } few && string.Join(", ", few) is { Length: < 120 } values ? $" ({values})" : column.Kind == ColumnKind.Days ? " (dates)" : column.Kind == ColumnKind.Numbers ? " (numbers)" : "");
                if ((room -= text.Length + 2) < 0) break;
                about.Append(named++ > 0 ? ", " : "").Append(text);
            }
            about.Append(named < table.Columns.Count ? $" and {table.Columns.Count - named} more. " : ". ");
        }
        var which = tables.Count > 1 ? $"\"table\":{{\"type\":\"string\",\"enum\":{JsonSerializer.Serialize([.. tables.Take(MostTables).Select(t => t.Name)], BrainJson.Default.ListString)}}}," : "";
        var schema = """{"type":"object","properties":{""" + which + Asks + "}";
        return new(Name, "Whole table", "Works out sums, averages, counts, the largest and the smallest from the whole table that the user has added.", schema, Hint: about.Append(programs ? $"It can do nothing else. To compare each row with the one before it, or for any other calculation, call {CodeTool.Name}." : "").ToString().TrimEnd());
    }

    static int Totals(Table table) => Enumerable.Range(0, table.Count).Count(table.IsTotal);

    /// <summary>What an assistant has, and this.</summary>
    /// <param name="question">What the user has written: see <see cref="UseAsync"/>.</param>
    /// <param name="pause">See <see cref="Table.OfAsync"/>.</param>
    public static IToolBox With(IToolBox others, IReadOnlyList<Table> tables, string? question, Func<ValueTask> pause, bool programs = false) => new Box(others, tables, question, pause, programs);

    sealed class Box(IToolBox others, IReadOnlyList<Table> tables, string? question, Func<ValueTask> pause, bool programs) : IToolBox
    {
        public Task<IReadOnlyList<ToolInfo>> ListAsync(IReadOnlyCollection<string>? only = null) => others.ListAsync(only);
        public Task<ToolResult> UseAsync(string name, string arguments, CancellationToken stop) => name == Name ? TableTool.UseAsync(tables, question, arguments, pause, stop, programs) : others.UseAsync(name, arguments, stop);
    }

    [GeneratedRegex(@"\b(weekdays?|days? of the week)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Weekdays();

    /// <summary>What a model means by the name of an operation. Null: there is none like it.</summary>
    static string? Operation(string name) => name.Trim().ToLowerInvariant() switch
    {
        "sum" or "total" or "add" => "sum",
        "average" or "avg" or "mean" => "average",
        "median" or "middle" => "median",
        "largest" or "max" or "maximum" or "highest" or "most" => "largest",
        "smallest" or "min" or "minimum" or "lowest" or "least" => "smallest",
        "count" or "number" or "how many" => "count",
        "rows" or "list" or "select" or "show" or "filter" => "rows",
        "different values" or "distinct" or "unique" or "values" => "different values",
        _ => null,
    };

    /// <summary>Small models call "count" as if it were a tool of its own (Qwen3 0.6B, 2026-12-28). When this tool was given and none has that name, this one is meant. Any other call stays as it is.</summary>
    public static AiToolCall Meaning(AiToolCall call, IReadOnlyList<ToolInfo> given)
    {
        if (given.Any(t => t.Name == call.Name) || !given.Any(t => t.Name == Name) || Operation(call.Name) is not { } operation) return call;
        try
        {
            if (JsonNode.Parse(call.ArgumentsJson) is not JsonObject arguments) return call;
            arguments["operation"] = operation;
            return call with { Name = Name, ArgumentsJson = arguments.ToJsonString() };
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException) { return call; } // the same name twice is an ArgumentException
    }

    /// <summary>Does what the model asks for. What is wrong with its question is in the result, with what it could ask instead.</summary>
    /// <param name="question">What the user has written. What that names of the table and the model leaves out is worked out, too: see <see cref="Meant"/>.</param>
    /// <param name="pause">See <see cref="Table.OfAsync"/>.</param>
    public static async Task<ToolResult> UseAsync(IReadOnlyList<Table> tables, string? question, string arguments, Func<ValueTask> pause, CancellationToken stop, bool programs = false)
    {
        try
        {
            using var json = JsonDocument.Parse(arguments);
            if (json.RootElement.ValueKind != JsonValueKind.Object) throw new FormatException("The arguments are missing.");
            string? Given(string name) => json.RootElement.TryGetProperty(name, out var value) && Text(value).Trim() is { Length: > 0 } text ? text : null;
            var table = Given("table") is { } which ? tables.FirstOrDefault(t => Same(t.Name, which)) ?? (tables.Count == 1 ? tables[0] : throw new FormatException($"There is no table \"{which}\". There are: {string.Join(", ", tables.Select(t => t.Name))}."))
                : tables.Count == 1 ? tables[0] : Containing(tables, [Given("column"), Given("group_by")]) ?? throw new FormatException($"Say which table: {string.Join(", ", tables.Select(t => t.Name))}.");
            return new(await new Query(table, Given("operation") ?? Given("function") ?? "", Given("column"), Given("where") ?? Given("filter"), Given("group_by"), await Meant.OfAsync(table, question, pause), question is not null && Weekdays().IsMatch(question), programs).AnswerAsync(pause, stop));
        }
        catch (Exception ex) when (ex is FormatException or JsonException) { return new(ex.Message, Failed: true); }
        catch (OverflowException) { return new("These numbers are too large to work with.", Failed: true); }
    }

    static Table? Containing(IReadOnlyList<Table> tables, IEnumerable<string?> columns)
    {
        var fitting = tables.Where(t => columns.OfType<string>().All(c => Find(t, c) >= 0)).ToList();
        return fitting.Count == 1 && columns.Any(c => c is not null) ? fitting[0] : null;
    }

    /// <summary>Models write a condition as text, as an object or as a list of either.</summary>
    static string Text(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString()!,
        JsonValueKind.Null => "",
        JsonValueKind.Array => string.Join(" and ", value.EnumerateArray().Select(Text)),
        JsonValueKind.Object => string.Join(" and ", value.EnumerateObject().Select(p => $"{p.Name} = {Text(p.Value)}")),
        _ => value.GetRawText(),
    };

    static bool Same(string one, string other) => Plain(one).Equals(Plain(other), StringComparison.OrdinalIgnoreCase);
    static string Plain(string text) => string.Concat(text.Where(c => char.IsLetterOrDigit(c) || c == '%'));

    /// <summary>The place of a column that a model means. -1: there is none, or it could be several.</summary>
    static int Find(Table table, string name)
    {
        name = name.Trim().Trim('"', '\'', '`', '[', ']');
        var columns = table.Columns;
        for (var c = 0; c < columns.Count; c++) if (columns[c].Title.Equals(name, StringComparison.OrdinalIgnoreCase)) return c;
        if (Plain(name).Length == 0) return -1;
        var same = Enumerable.Range(0, columns.Count).Where(c => Same(columns[c].Title, name)).ToList();
        if (same.Count == 0) same = [.. Enumerable.Range(0, columns.Count).Where(c => Plain(columns[c].Title).Contains(Plain(name), StringComparison.OrdinalIgnoreCase) || Plain(columns[c].Title) is { Length: > 2 } title && Plain(name).Contains(title, StringComparison.OrdinalIgnoreCase))];
        return same.Count == 1 ? same[0] : -1;
    }

    enum Part { Day, Month, Quarter, Year, Weekday }

    sealed partial class Query(Table table, string operation, string? column, string? where, string? groupBy, Meant meant, bool weekdays, bool programs)
    {
        readonly List<string> _notes = [];

        int Column(string name) => Find(table, name) is >= 0 and var c ? c : throw new FormatException($"There is no column \"{name}\". The columns are: {string.Join(", ", table.Columns.Take(60).Select(o => o.Title))}.");

        public async Task<string> AnswerAsync(Func<ValueTask> pause, CancellationToken stop)
        {
            var what = Operation(operation) ?? throw new FormatException($"There is no operation \"{operation}\". There are: sum, average, median, largest, smallest, count, rows, different values.{(programs ? $" For anything else, call {CodeTool.Name}." : "")}");
            var of = column is null or "*" ? -1 : Column(column);
            if (of < 0 && what is "sum" or "average" or "median" or "largest" or "smallest" && of < 0)
                of = Enumerable.Range(0, table.Columns.Count).Where(c => table.Columns[c].Kind == ColumnKind.Numbers).ToList() is [var only] ? only : throw new FormatException($"Say which column. With numbers there are: {Named(ColumnKind.Numbers)}.");
            _of = of;
            var (group, part) = groupBy is null ? (-1, Part.Day) : Grouping(groupBy);
            if (weekdays && part == Part.Day && group >= 0 && table.Columns[group].Kind == ColumnKind.Days) part = Part.Weekday; // it writes only the name of the column
            var test = where is null || !where.Any(char.IsLetterOrDigit) ? null : Condition(where); // small models also write "!=" and nothing else

            var (rows, totals) = (new List<int>(), 0);
            foreach (var loose in new[] { false, true })
            {
                _loose = loose;
                for (var r = 0; r < table.Count; r++)
                {
                    if ((r & 63) == 0) { stop.ThrowIfCancellationRequested(); await pause(); }
                    if (test is not null && !test(r)) continue;
                    if (table.IsTotal(r)) totals++; else rows.Add(r);
                }
                if (rows.Count > 0 || !_words) break; // nothing is exactly that word: then rows that contain it
                if (loose) break;
                totals = 0;
            }
            if (_loose && rows.Count > 0) _notes.Add("No cell is exactly that, so rows that contain it were taken.");
            if (totals > 0) _notes.Add(totals == 1 ? "A row with the total was left out." : $"{totals} rows with totals were left out.");
            if (table.Cut) _notes.Add("The file is longer than what is kept of it: rows at its end are missing here. Tell the user.");

            var condition = test is null || rows.Count + totals == table.Count ? "" : $" where {where!.Trim()}";
            var title = of < 0 ? "" : table.Columns[of].Title;
            var answer = rows.Count == 0 ? test is null ? "The table has no rows." : $"No row fits to: {where!.Trim()}.{Hints()}"
                : group >= 0 ? Grouped(what, of, rows, group, part, condition)
                : Meant();

            string Meant()
            {
                var narrower = Narrower(rows).ConvertAll(n => (n.Rows, Condition: (condition.Length > 0 ? condition + " and " : " where ") + n.Condition));
                var parts = narrower switch { [] => Parts(what, of, rows, condition), [var one] => Parts(what, of, one.Rows, one.Condition), _ => "" };
                var text = narrower.Count == 0 ? Answer(rows, condition) : $"{string.Join('\n', narrower.Select(n => Answer(n.Rows, n.Condition)))}\n{(condition.Length > 0 ? "Without that" : "For all rows")}: {InShort(what, of, rows)}";
                return parts.Length == 0 ? text : what is "largest" or "smallest" && !meant.Which.Any(c => c != of) ? $"{text}\n{parts}" : $"{parts}\n{text}";
            }

            string Answer(List<int> rows, string condition) =>
                what switch
                {
                    "count" => Counted(of, rows, condition),
                    "rows" => Listed(rows, of, condition),
                    "different values" => Different(of < 0 ? throw new FormatException("Say which column.") : of, rows, condition),
                    "largest" or "smallest" => Extreme(what, of, rows, condition),
                    _ => Added(what, of, rows, condition),
                };
            if (_without.Count > 0) _notes.Add(_without.Count == 1 ? $"One cell in {title} has no number." : $"{_without.Count} cells in {title} have no number.");
            foreach (var unsure in _days.Where(c => table.Columns[c].Unsure).Distinct()) _notes.Add($"It is not certain whether {table.Columns[unsure].Title} has the day or the month first: 03/04/2026 was read as the 4th of March.");
            return _notes.Count == 0 ? answer : $"{answer}\n({string.Join(" ", _notes)})";
        }

        string Named(ColumnKind kind) => string.Join(", ", table.Columns.Where(c => c.Kind == kind).Select(c => c.Title)) is { Length: > 0 } names ? names : "none";

        /// <summary>What there is instead, for the columns that were asked for.</summary>
        string Hints() => string.Concat(_asked.Distinct().Select(c => table.Columns[c]).Where(c => c.Few is not null).Select(c => $" {c.Title} has: {string.Join(", ", c.Few!)}."));

        // -------------------------------------------------------------- working it out

        readonly HashSet<int> _without = []; // rows with something in the column that is no number
        int _of = -1;

        /// <summary>One number of many.</summary>
        static decimal One(string what, IReadOnlyCollection<decimal> all)
        {
            if (what == "sum") return all.Sum();
            if (what != "median") return all.Average();
            List<decimal> sorted = [.. all.Order()];
            return (sorted[(sorted.Count - 1) / 2] + sorted[sorted.Count / 2]) / 2;
        }

        /// <summary>A sum, an average or a median. What is counted in different units is never put together.</summary>
        string Worked(string what, int of, IReadOnlyList<int> rows)
        {
            var units = new Dictionary<string, (List<decimal> All, int Decimals)>();
            foreach (var r in rows)
            {
                if (!table.Number(r, of, out var value, out var unit, out var decimals)) { if (of == _of && table[r, of].Length > 0) _without.Add(r); continue; }
                var had = units.GetValueOrDefault(unit);
                units[unit] = (had.All ?? [], Math.Max(had.Decimals, decimals));
                units[unit].All.Add(value);
            }
            if (units.Count == 0) throw new FormatException($"{table.Columns[of].Title} has no numbers. Columns with numbers: {Named(ColumnKind.Numbers)}.");
            if (units.Count == 2 && units.Remove("", out var bare)) // some cells have no unit: they mean the same as the others
            {
                var (unit, with) = units.Single();
                units[unit] = ([.. with.All, .. bare.All], Math.Max(with.Decimals, bare.Decimals));
            }
            return string.Join(" and ", units.OrderByDescending(u => u.Value.All.Count).Select(u => Written.Show(One(what, u.Value.All), u.Key, u.Value.Decimals, what == "sum" ? 0 : 2)));
        }

        string Added(string what, int of, IReadOnlyList<int> rows, string condition) => what == "sum"
            ? $"Sum of {table.Columns[of].Title}{condition}: {Worked("sum", of, rows)} (from {Rows(rows.Count)})"
            : $"{Title(what)} of {table.Columns[of].Title}{condition}: {Worked(what, of, rows)} (from {Rows(rows.Count)} with a sum of {Worked("sum", of, rows)})";

        static string Title(string what) => what switch { "sum" => "Sum", "median" => "Median", _ => "Average" };

        static string Rows(int count) => count == 1 ? "1 row" : $"{count} rows";

        string Counted(int of, List<int> rows, string condition)
        {
            var filled = of < 0 ? rows.Count : rows.Count(r => table[r, of].Length > 0);
            var text = $"{Rows(filled)}{condition}{(filled < rows.Count ? $" with something in {table.Columns[of].Title}, and {rows.Count - filled} without" : "")}";
            if (of >= 0 && filled > 0 && table.Columns[of].Kind == ColumnKind.Numbers && !_asked.Contains(of)) // small models count when they want the sum
                text = filled == rows.Count ? Added("sum", of, rows, condition) : $"{text}. Their sum is {Worked("sum", of, rows)}";
            else if (of >= 0 && Values(of, rows) is { Count: > 1 } all)
                text += $". {all.Count} different values in {table.Columns[of].Title}: {string.Join(", ", all.Take(all.Count > 12 ? 5 : 12).Select(v => $"{v.Key} ({v.Count})"))}{(all.Count > 12 ? $" and {all.Count - 5} more" : "")}";
            foreach (var c in meant.Columns.Where(c => c != of && table.Columns[c].Kind == ColumnKind.Numbers && !_asked.Contains(c)).Take(3)) text += $". Sum of {table.Columns[c].Title}: {Worked("sum", c, rows)}";
            return text;
        }

        List<(string Key, int Count)> Values(int column, IEnumerable<int> rows) =>
            [.. rows.Select(r => table[r, column]).Where(v => v.Length > 0).GroupBy(v => v, StringComparer.OrdinalIgnoreCase).Select(g => (g.Key.Length > 80 ? g.Key[..80] + "..." : g.Key, g.Count())).OrderByDescending(v => v.Item2)];

        // -------------------------------------------------------------- what the user has named

        /// <summary>The rows with what the question names and the model has left out.</summary>
        List<(string Condition, List<int> Rows)> Narrower(List<int> rows)
        {
            var missing = meant.Values.Where(v => !_asked.Contains(v.Key)).OrderBy(v => v.Key).ToList();
            var one = missing.Where(m => m.Value.Count == 1).Select(m => (Column: m.Key, Value: m.Value[0])).ToList();
            foreach (var each in new[] { one, [.. one.Where(o => !o.Value.IsPart)] })
            {
                var several = missing.Find(m => m.Value.Count > 1); // "Rome and Oslo"
                var all = several.Value is null ? [each] : several.Value.Select(v => each.Append((Column: several.Key, Value: v)).ToList());
                var found = all.Where(a => a.Count > 0).Select(a => (string.Join(" and ", a.Select(o => $"{table.Columns[o.Column].Title} {(o.Value.IsPart ? "contains" : "=")} {o.Value.Text}")), rows.FindAll(r => a.TrueForAll(o => o.Value.Fits(table[r, o.Column]))))).Where(f => f.Item2.Count > 0).ToList();
                if (found.Count > 0) return found.Exists(f => f.Item2.Count == rows.Count) ? [] : found;
            }
            return [];
        }

        string InShort(string what, int of, List<int> rows) => what switch
        {
            "sum" or "average" or "median" => $"{Worked(what, of, rows)} (from {Rows(rows.Count)})",
            "largest" or "smallest" => $"the {what} {table.Columns[of].Title} is {table[Sorted(what, of, rows)[0].Row, of]}",
            "different values" => $"{Values(of, rows).Count} different values",
            _ when of >= 0 && table.Columns[of].Kind == ColumnKind.Numbers && !_asked.Contains(of) => $"{Worked("sum", of, rows)} (from {Rows(rows.Count)})",
            _ => Rows(rows.Count),
        };

        /// <summary>"Which city...": the same for each of them.</summary>
        string Parts(string what, int of, List<int> rows, string condition)
        {
            const int Most = 5;
            if (what is "rows" or "different values" || of >= 0 && what != "count" && table.Columns[of].Kind == ColumnKind.Days) return "";
            var lines = new List<string>();
            foreach (var c in meant.Columns.Where(c => c != of && !_asked.Contains(c) && !meant.Values.ContainsKey(c) && table.Columns[c].Kind == ColumnKind.Words).OrderByDescending(meant.Which.Contains).Take(2))
            {
                var groups = rows.Where(r => table[r, c].Length > 0).GroupBy(r => table[r, c], StringComparer.OrdinalIgnoreCase).ToList();
                if (groups.Count < 2 || groups.Count == rows.Count) continue;
                var numbers = of >= 0 && table.Columns[of].Kind == ColumnKind.Numbers && !(what == "count" && _asked.Contains(of));
                var how = !numbers ? "count" : what is "average" or "median" ? what : "sum";
                decimal Of(IEnumerable<int> some) => some.Select(r => table.Number(r, of, out var value, out _, out _) ? value : (decimal?)null).OfType<decimal>().ToList() is not { Count: > 0 } all ? 0 : One(how, all);
                var sorted = groups.ConvertAll(g => (g.Key, Rows: g.ToList(), Value: how == "count" ? g.Count() : Of(g)));
                sorted = [.. what == "smallest" ? sorted.OrderBy(s => s.Value) : sorted.OrderByDescending(s => s.Value)];
                lines.Add($"{(how == "count" ? "Rows" : $"{Title(how)} of {table.Columns[of].Title}")} for each {table.Columns[c].Title}{condition}, the {(what == "smallest" ? "smallest" : "largest")} first: "
                    + string.Join(", ", sorted.Take(Most).Select(s => $"{s.Key} {(how == "count" ? s.Rows.Count : s.Rows.Exists(r => table.Number(r, of, out _, out _, out _)) ? Worked(how, of, s.Rows) : "no number")}")) + (sorted.Count > Most ? $" and {sorted.Count - Most} more" : ""));
            }
            return string.Join('\n', lines);
        }

        string Line(int row)
        {
            var text = new StringBuilder();
            for (var c = 0; c < table.Columns.Count && text.Length < 500; c++) if (table[row, c] is { Length: > 0 } cell) text.Append(text.Length > 0 ? " | " : "").Append(table.Columns[c].Title).Append(": ").Append(cell.Length > 120 ? cell[..120] + "..." : cell);
            return text.ToString();
        }

        string Listed(List<int> rows, int of, string condition)
        {
            var text = new StringBuilder($"{rows.Count} {(rows.Count == 1 ? "row" : "rows")}{condition}{(rows.Count > MostRows ? $". The first {MostRows}" : "")}:");
            foreach (var r in rows.Take(MostRows))
            {
                var line = of >= 0 && table.Columns.Count > 8 ? $"{table.Columns[0].Title}: {table[r, 0]} | {table.Columns[of].Title}: {table[r, of]}" : Line(r);
                if (text.Length + line.Length > Tools.LongestResult - 600) { text.Append("\n(and more, for which there is no room)"); break; }
                text.Append('\n').Append(line);
            }
            return text.ToString();
        }

        string Different(int of, List<int> rows, string condition)
        {
            var all = rows.Select(r => table[r, of]).Where(v => v.Length > 0).GroupBy(v => v, StringComparer.OrdinalIgnoreCase).OrderByDescending(g => g.Count()).ToList();
            return $"{all.Count} different values in {table.Columns[of].Title}{condition}{(all.Count > MostGroups ? $". The {MostGroups} most frequent" : "")}, with how many rows have each: {string.Join(", ", all.Take(MostGroups).Select(g => $"{(g.Key.Length > 80 ? g.Key[..80] + "..." : g.Key)} ({g.Count()})"))}";
        }

        List<(decimal Value, int Row, string Unit)> Sorted(string what, int of, List<int> rows)
        {
            var found = new List<(decimal Value, int Row, string Unit)>();
            var days = table.Columns[of].Kind == ColumnKind.Days;
            if (days) _days.Add(of);
            foreach (var r in rows)
                if (days) { if (table.Day(r, of, out var day)) found.Add((day.Ticks, r, "")); }
                else if (table.Number(r, of, out var value, out var unit, out _)) found.Add((value, r, unit));
                else if (table[r, of].Length > 0) _without.Add(r);
            if (found.Count == 0) throw new FormatException($"{table.Columns[of].Title} has no numbers. Columns with numbers: {Named(ColumnKind.Numbers)}. To see which value is there most often, use the operation different values.");
            return [.. what == "largest" ? found.OrderByDescending(f => f.Value) : found.OrderBy(f => f.Value)];
        }

        string Extreme(string what, int of, List<int> rows, string condition)
        {
            var (days, sorted) = (table.Columns[of].Kind == ColumnKind.Days, Sorted(what, of, rows));
            if (sorted.Select(f => f.Unit).Where(u => u.Length > 0).Distinct().Count() > 1) _notes.Add("Not all are in the same unit, so they cannot really be compared.");
            var best = sorted.TakeWhile(f => f.Value == sorted[0].Value).ToList();
            var text = new StringBuilder($"{(days ? what == "largest" ? "The latest" : "The earliest" : $"The {what} single")} {table.Columns[of].Title}{condition} is {table[sorted[0].Row, of]}{(best.Count > 1 ? $", in {best.Count} rows" : "")}. {(best.Count > 1 ? "The first of them" : "Its row")}: {Line(sorted[0].Row)}");
            var next = sorted.Skip(best.Count > 1 ? 1 : best.Count).Take(4).ToList();
            if (next.Count > 0) text.Append("\nAfter it: ").AppendJoin("; ", next.Select(f => Line(f.Row)));
            return text.ToString();
        }

        string Grouped(string what, int of, List<int> rows, int group, Part part, string condition)
        {
            var days = table.Columns[group].Kind == ColumnKind.Days;
            if (days) _days.Add(group);
            if (days && part == Part.Day && groupBy is not null && rows.Select(r => table.Day(r, group, out var d) ? d.Date : default).Distinct().Count() > 31) (part, _) = (Part.Month, 0);
            var groups = rows.GroupBy(r => Key(r), StringComparer.OrdinalIgnoreCase).ToList();
            if (what is "rows" or "different values") what = "count";
            var all = groups.ConvertAll(g =>
            {
                if (what == "count") return (g.Key, Value: (decimal)g.Count(), Text: $"{g.Count()}");
                var numbers = g.Where(r => table.Number(r, of, out _, out _, out _)).ToList();
                if (numbers.Count == 0) return (g.Key, Value: decimal.MinValue, Text: "no number");
                decimal Of(int r) => table.Number(r, of, out var value, out _, out _) ? value : 0;
                if (what is "sum" or "average" or "median") return (g.Key, Value: One(what, numbers.ConvertAll(Of)), Text: Worked(what, of, [.. g]));
                var best = what == "largest" ? numbers.MaxBy(Of) : numbers.MinBy(Of);
                return (g.Key, Value: Of(best), Text: table[best, of]);
            });
            var sorted = (days ? all.OrderBy(a => a.Key.Length == 0).ThenBy(a => a.Key, StringComparer.Ordinal) : what == "smallest" ? all.OrderBy(a => a.Value) : all.OrderByDescending(a => a.Value)).ToList();
            var by = days && part != Part.Day ? $"{part.ToString().ToLowerInvariant()} of {table.Columns[group].Title}" : table.Columns[group].Title;
            var head = what switch { "count" => "Rows", "sum" or "average" or "median" => $"{Title(what)} of {table.Columns[of].Title}", _ => $"The {what} {table.Columns[of].Title}" };
            var text = new StringBuilder($"{head} for each {by}{condition}{(days ? "" : what == "smallest" ? ", the smallest first" : ", the largest first")}:");
            foreach (var (key, _, value) in sorted.Take(MostGroups)) text.Append('\n').Append(key.Length == 0 ? "(empty)" : key.Length > 80 ? key[..80] + "..." : part == Part.Weekday && days ? key[2..] : key).Append(": ").Append(value);
            if (sorted.Count > MostGroups) text.Append($"\nand {sorted.Count - MostGroups} more");
            return text.ToString();

            string Key(int row)
            {
                if (!days) return table[row, group];
                if (!table.Day(row, group, out var day)) return "";
                return part switch
                {
                    Part.Year => $"{day.Year}",
                    Part.Quarter => $"{day.Year} Q{(day.Month + 2) / 3}",
                    Part.Month => day.ToString("yyyy-MM", CultureInfo.InvariantCulture),
                    Part.Weekday => $"{((int)day.DayOfWeek + 6) % 7} {day.DayOfWeek}", // Monday first
                    _ => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                };
            }
        }

        /// <summary>"Country", "month of Date", "Date by year".</summary>
        (int Column, Part Part) Grouping(string text)
        {
            if (Enumerable.Range(0, table.Columns.Count).Where(i => Same(table.Columns[i].Title, text)).ToList() is [var plain] && table.Columns[plain].Kind != ColumnKind.Days) return (plain, Part.Day); // a column can be called "Month"
            var part = PartOf().Match(text) is { Success: true } m ? m.Groups[1].Value.ToLowerInvariant() switch { "month" => Part.Month, "year" => Part.Year, "quarter" => Part.Quarter, "weekday" or "day of the week" or "day of week" => Part.Weekday, _ => Part.Day } : Part.Day;
            var rest = part == Part.Day ? text : PartOf().Replace(text, " ", 1);
            var days = Enumerable.Range(0, table.Columns.Count).Where(c => table.Columns[c].Kind == ColumnKind.Days).ToList();
            var c = Find(table, Small().Replace(rest, " ")) is >= 0 and var found ? found : part != Part.Day && days.Count == 1 ? days[0] : Column(text);
            if (part != Part.Day && table.Columns[c].Kind != ColumnKind.Days) throw new FormatException($"{table.Columns[c].Title} has no dates. Columns with dates: {Named(ColumnKind.Days)}.");
            return (c, part);
        }

        [GeneratedRegex(@"\b(month|year|quarter|weekday|day of (?:the )?week)s?\b", RegexOptions.IgnoreCase)]
        private static partial Regex PartOf();

        [GeneratedRegex(@"\b(of|by|the|in|from|per)\b|[()]", RegexOptions.IgnoreCase)]
        private static partial Regex Small();

        // -------------------------------------------------------------- which rows

        bool _loose, _words;
        readonly List<int> _asked = [], _days = [];

        /// <summary>Conditions with "and" and "or". "And" binds more.</summary>
        /// <returns>Null: nothing of it is left, so all rows are meant.</returns>
        Predicate<int>? Condition(string text)
        {
            text = text.Trim();
            if (text.StartsWith("where ", StringComparison.OrdinalIgnoreCase)) text = text[6..];
            var (any, all) = (new List<List<Predicate<int>>> { new() }, new List<(string Text, bool Or)>());
            var or = false;
            foreach (var part in Joined(text))
            {
                if (part.Sign is { } sign) { or = sign; continue; }
                // "Company = Smith and Sons" is one condition, and so is "between 5 and 10"
                if (all.Count > 0 && !Sign().IsMatch(part.Text)) all[^1] = ($"{all[^1].Text} {(or ? "or" : "and")} {part.Text}", all[^1].Or);
                else all.Add((part.Text, or));
            }
            all = all.ConvertAll(a => (a.Text.Trim().Trim('(', ')').Trim(), a.Or));
            if (all.Exists(a => IsInvented(a.Text)))
            {
                var kept = all.FindAll(a => !IsInvented(a.Text) && !IsUnsaid(a.Text)); // what stands beside an invented one is no better, unless the user has said it
                _notes.Add($"Left out, because the user did not ask for it: {string.Join(", ", all.Except(kept).Select(a => a.Text))}.");
                all = kept;
                where = string.Join(" ", all.Select((a, i) => i == 0 ? a.Text : $"{(a.Or ? "or" : "and")} {a.Text}"));
                if (all.Count == 0) return null;
            }
            foreach (var (one, isOr) in all)
            {
                if (isOr && any[^1].Count > 0) any.Add([]);
                any[^1].Add(One(one));
            }
            return row => any.Exists(every => every.TrueForAll(test => test(row)));
        }

        /// <summary>
        /// Small models fill in a condition because there is a place for one (Qwen3 0.6B, 2026-12-28): with a column that this table does not have, with one city when the question is which city, or with shelves when it is
        /// about chairs. Only what cannot be meant counts here. "Gender = F" for a question about women is no word of the user either, and right.
        /// </summary>
        bool IsInvented(string condition)
        {
            if (!meant.IsKnown || Sides(condition) is not var (name, equal, value)) return false;
            if (Find(table, name) is not (>= 0 and var c)) return !meant.Says(name) && !meant.Says(value);
            return equal && table.Columns[c].Kind == ColumnKind.Words && !meant.Says(value) && (meant.Which.Contains(c) || meant.Values.TryGetValue(c, out var named) && !named.Exists(n => n.Fits(value) || n.Text.Contains(value, StringComparison.OrdinalIgnoreCase)));
        }

        /// <summary>A condition with words that are not in the question.</summary>
        bool IsUnsaid(string condition) => Sides(condition) is var (name, equal, value) && (Find(table, name) is not (>= 0 and var c) || equal && table.Columns[c].Kind == ColumnKind.Words) && !meant.Says(value);

        /// <summary>Of "City = Rome" the two sides. Null: it has no value.</summary>
        static (string Name, bool Equal, string Value)? Sides(string condition) => Sign().Match(condition) is { Success: true } sign && condition[(sign.Index + sign.Length)..].Trim(' ', '"', '\'') is { Length: > 0 } value
            ? (condition[..sign.Index], sign.Value is "=" or "==", value) : null;

        /// <summary>The conditions and what stands between them. Between quotation marks there is only text.</summary>
        static IEnumerable<(string Text, bool? Sign)> Joined(string text)
        {
            var from = 0;
            foreach (Match m in Between().Matches(text))
            {
                if (!m.Groups[1].Success) continue; // a text in quotation marks
                yield return (text[from..m.Index], null);
                yield return ("", m.Groups[1].Value.ToLowerInvariant() is "or" or "||");
                from = m.Index + m.Length;
            }
            yield return (text[from..], null);
        }

        [GeneratedRegex("""(?<==\s*|[<>]\s*|\s)(?:"[^"]*"|'[^']*'(?!\w))|\s*(?:\b(and|or)\b|(&&|\|\|))\s*""", RegexOptions.IgnoreCase)]
        private static partial Regex Between();

        [GeneratedRegex(@"(!=|<>|>=|<=|==|=|>|<|\u2265|\u2264|\bis not\b|\bnot in\b|\bis\b|\bequals\b|\bcontains\b|\bincludes\b|\blike\b|\bstarts with\b|\bends with\b|\bbetween\b|\bin\b|\bbefore\b|\bafter\b)", RegexOptions.IgnoreCase)]
        private static partial Regex Sign();

        Predicate<int> One(string text)
        {
            // The title itself can have such a word or sign: "Date of entry (is known)"
            var title = Enumerable.Range(0, table.Columns.Count).Where(i => text.TrimStart('"', '\'', '`', '[').StartsWith(table.Columns[i].Title, StringComparison.OrdinalIgnoreCase)).OrderByDescending(i => table.Columns[i].Title.Length).Select(i => (int?)i).FirstOrDefault();
            var from = title is { } t ? text.IndexOf(table.Columns[t].Title, StringComparison.OrdinalIgnoreCase) + table.Columns[t].Title.Length : 0;
            if (Sign().Match(text, from) is not { Success: true } sign) throw new FormatException($"\"{text}\" is no condition. Write it like this: {table.Columns[0].Title} = {(table.Count > 0 ? table[0, 0] : "...")}");
            var c = title is { } known && text[from..sign.Index].Trim(' ', '"', '\'', '`', ']').Length == 0 ? known : Column(text[..sign.Index]);
            _asked.Add(c);
            var value = text[(sign.Index + sign.Length)..].Trim();
            var op = sign.Value.ToLowerInvariant() switch { "==" or "is" or "equals" => "=", "<>" or "is not" => "!=", "\u2265" => ">=", "\u2264" => "<=", "includes" => "contains", "before" => "<", "after" => ">", var other => other };
            if (op is "=" or "!=" && value.StartsWith("not ", StringComparison.OrdinalIgnoreCase) && op == "=") (op, value) = ("!=", value[4..]);
            if (op is "in" or "not in")
            {
                var each = value.Trim('(', ')', '[', ']').Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(v => Test(c, "=", Bare(v))).ToList();
                return op == "in" ? row => each.Exists(e => e(row)) : row => !each.Exists(e => e(row));
            }
            if (op == "between")
            {
                if (value.Split(" and ", 2, StringSplitOptions.TrimEntries) is not [var low, var high]) throw new FormatException($"Write it like this: {table.Columns[c].Title} between 5 and 10");
                var (least, most) = (Test(c, ">=", Bare(low)), Test(c, "<=", Bare(high)));
                return row => least(row) && most(row);
            }
            return Test(c, op, Bare(value));

            static string Bare(string value) => value.Trim().TrimEnd(';') is [('"' or '\'') and var mark, .. var inside, var end] && mark == end ? inside.Trim() : value.Trim();
        }

        Predicate<int> Test(int c, string op, string value)
        {
            var column = table.Columns[c];
            if (op == "like")
            {
                var (begins, ends) = (!value.StartsWith('%'), !value.EndsWith('%'));
                (op, value) = (begins && !ends ? "starts with" : ends && !begins ? "ends with" : begins ? "=" : "contains", value.Trim('%'));
            }
            if (value.Length == 0 || value.ToLowerInvariant() is "empty" or "null" or "blank" or "nothing" && column.Few?.Contains(value, StringComparer.OrdinalIgnoreCase) != true)
                return op switch { "=" => row => table[row, c].Length == 0, "!=" or ">" => row => table[row, c].Length > 0, _ => throw new FormatException($"What is {column.Title} compared with?") };
            if (op is "contains" or "starts with" or "ends with")
                return row => table[row, c] is var cell && (op == "contains" ? cell.Contains(value, StringComparison.OrdinalIgnoreCase) : op == "starts with" ? cell.StartsWith(value, StringComparison.OrdinalIgnoreCase) : cell.EndsWith(value, StringComparison.OrdinalIgnoreCase));
            if (column.Kind == ColumnKind.Numbers && (Written.TryNumber(value, value.Contains(column.Point) && Written.PointOf(value) is null ? column.Point : Written.PointOf(value) ?? '.', out var number, out _, out _) || Written.TryTime(value, out number)))
                return row => table.Number(row, c, out var its, out _, out _) ? op switch { "=" => its == number, "!=" => its != number, ">" => its > number, ">=" => its >= number, "<" => its < number, _ => its <= number } : op == "!=";
            if (column.Kind == ColumnKind.Days)
            {
                _days.Add(c);
                if (Span(value, column.MonthFirst) is var (from, to)) // a day, a month or a year
                    return row => table.Day(row, c, out var day) ? op switch { "=" => day >= from && day < to, "!=" => day < from || day >= to, ">" => day >= to, ">=" => day >= from, "<" => day < from, _ => day < to } : op == "!=";
                if (Written.Month(value) is > 0 and var month) return row => table.Day(row, c, out var day) && op switch { "=" => day.Month == month, "!=" => day.Month != month, ">" => day.Month > month, ">=" => day.Month >= month, "<" => day.Month < month, _ => day.Month <= month };
                throw new FormatException($"\"{value}\" is no date. Write it like 2026-12-25, or 2026-12 for a month.");
            }
            if (op is not ("=" or "!=")) throw new FormatException($"{column.Title} has words, which are not larger or smaller. Use = or contains.");
            _words = true;
            return op == "=" ? row => _loose ? table[row, c].Contains(value, StringComparison.OrdinalIgnoreCase) : table[row, c].Equals(value, StringComparison.OrdinalIgnoreCase)
                : row => !table[row, c].Equals(value, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>From when to when: "2026", "2026-12", "December 2026", "2026 Q4", "2026-12-25".</summary>
        static (DateTime From, DateTime To)? Span(string text, bool monthFirst)
        {
            if (Written.TryDay(text, monthFirst, out var day)) return day.TimeOfDay == default ? (day, day.AddDays(1)) : (day, day.AddMinutes(1));
            var numbers = Digits().Matches(text).Select(m => int.Parse(m.Value, CultureInfo.InvariantCulture)).ToList();
            if (numbers.FindIndex(n => n is >= 1000 and < 9999) is not (>= 0 and var at)) return null;
            var year = new DateTime(numbers[at], 1, 1);
            var words = Letters().Matches(text).Select(m => m.Value).ToList();
            if (numbers.Count == 1) return words switch { [] => (year, year.AddYears(1)), [var word] when Written.Month(word) is > 0 and var m => (year.AddMonths(m - 1), year.AddMonths(m)), _ => null };
            var other = numbers[1 - at];
            if (numbers.Count > 2) return null;
            if (words is [var q] && q.Equals("q", StringComparison.OrdinalIgnoreCase) && other is >= 1 and <= 4) return (year.AddMonths(other * 3 - 3), year.AddMonths(other * 3));
            return words.Count == 0 && other is >= 1 and <= 12 ? (year.AddMonths(other - 1), year.AddMonths(other)) : null;
        }

        [GeneratedRegex(@"\d{1,4}")]
        private static partial Regex Digits();

        [GeneratedRegex(@"[A-Za-z]+")]
        private static partial Regex Letters();
    }
}
