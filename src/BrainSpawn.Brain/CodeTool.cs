using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Jint;
using Jint.Native;
using Jint.Runtime;
using Jint.Runtime.Interop;

namespace BrainSpawn.Brain;

/// <summary>What a program has printed, or why it did not get to its end.</summary>
/// <param name="Files">What it has made for the user.</param>
public sealed record CodeResult(string Text, bool Failed = false, List<MadeFile>? Files = null);

/// <summary>A file out of a program. It is small, and stays with the answer.</summary>
/// <param name="Text">What is in it: as it is, or in base64 when it is not text.</param>
/// <param name="Narrow">A chart once more, for a narrow screen.</param>
public sealed record MadeFile(string Name, string Text, bool Coded = false, string? Narrow = null)
{
    public const int Most = 8, Longest = 300_000;

    /// <summary>It is shown as a picture. Nothing in it can act: a browser runs no scripts in a picture.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public string? Picture => Path.GetExtension(Name).ToLowerInvariant() switch { ".svg" => "image/svg+xml", ".png" => "image/png", ".jpg" or ".jpeg" => "image/jpeg", ".gif" => "image/gif", ".webp" => "image/webp", _ => null };

    [System.Text.Json.Serialization.JsonIgnore] public byte[] Bytes => Coded ? Convert.FromBase64String(Text) : Encoding.UTF8.GetBytes(Text);

    public static MadeFile Of(string path, ReadOnlySpan<byte> bytes)
    {
        try { if (!bytes.Contains((byte)0)) return new(path, new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes)); }
        catch (DecoderFallbackException) { }
        return new(path, Convert.ToBase64String(bytes), Coded: true);
    }
}

/// <summary>A result on its way out of a worker or a process.</summary>
[System.Text.Json.Serialization.JsonSerializable(typeof(CodeResult))] public sealed partial class CodeJson : System.Text.Json.Serialization.JsonSerializerContext;

public enum CodeLanguage { JavaScript, Python }

/// <summary>Runs a program away from everything else, where it can be ended at any moment.</summary>
public interface ICodeRunner
{
    /// <summary>Throws only when it was stopped.</summary>
    /// <param name="tables">What the program finds in "tables" (<see cref="CodeTool.RowsAsync"/>). Null: there are none.</param>
    Task<CodeResult> RunAsync(CodeLanguage language, string code, string? tables, CancellationToken stop);
}

/// <summary>
/// A model writes a small program and reads what it prints, in Python (<see cref="Python.PythonProgram"/>) or in JavaScript. The interpreter for that (Jint) is .NET through and through: it has no files, no network and
/// no page to give away, on the desktop and in a browser alike. It does not hold against everything, though: some programs take their whole process down (stack overflow), and one
/// huge multiplication does not look at the clock. So <see cref="Run"/> is only called in a worker (browser) or a process of its own (desktop), see <see cref="ICodeRunner"/>.
/// </summary>
public static partial class CodeTool
{
    public const string Name = "run_code";

    public static readonly ToolInfo Info = new(Name, "Run code", "Runs a small Python program and returns what it prints. The program can't reach files, the internet or this app.",
        """{"type":"object","properties":{"code":{"type":"string","description":"Python. Print each result with print()"}},"required":["code"]}""",
        Hint: "Use it for anything with many steps: counting letters or words, sums of many numbers, dates and days of the week, sorting, statistics, charts, or to check code. Write every function that the program needs. The user sees charts drawn with matplotlib.pyplot, and files that it writes.");

    /// <summary>Smaller models (in bytes) rather lose by it. Qwen3 0.6B printed the numbers of the question instead of calculating with them: 1 of 8 right with the tool, 3 without. Qwen3 1.7B: 6 with, 4 without (2027-01-01, CodeModelTests).</summary>
    public const long Programs = 1_000_000_000;

    /// <summary>How long a program may compute.</summary>
    public static readonly TimeSpan Longest = TimeSpan.FromSeconds(10);

    /// <summary>After that, whoever has started it ends it from outside.</summary>
    /// <param name="tables">They are read before the clock of the program starts. In a browser that took 12 seconds for 3 million characters on an old laptop, and a phone may be slower.</param>
    public static TimeSpan Patience(string? tables) => Longest + TimeSpan.FromSeconds(5 + (tables?.Length ?? 0) / 50_000);

    /// <summary>Of a program, in characters.</summary>
    public const int LongestCode = 100_000;

    const int MostPrinted = 20_000; // more than any model is told of it (Tools.LongestResult)
    const long Memory = 128_000_000;

    public static readonly CodeResult TooLong = new($"The program was stopped: it did not end within {Longest.TotalSeconds:0} seconds.", Failed: true);
    public static readonly CodeResult Broke = new("The program was stopped: it called itself without end, or needed too much memory.", Failed: true);

    /// <summary>Of all tables together, as JSON, in characters. A program gets none that would go beyond it.</summary>
    public const int LongestTables = 8_000_000;

    const int MostTables = 8;

    /// <summary>The tool in a chat with tables. What it says of itself shows a row of each, because models make up the names of columns otherwise.</summary>
    public static ToolInfo For(ToolInfo tool, IReadOnlyList<Table> tables)
    {
        if (tables.Count == 0) return tool;
        var about = new StringBuilder($"{tool.Hint} The program has the user's tables in the variable tables, each as an array of rows. Never copy rows or numbers into the program:");
        foreach (var table in tables.Take(MostTables)) about.Append($" tables[{Quoted(table.Name)}] has {Enumerable.Range(0, table.Count).Count(r => !table.IsTotal(r))} rows like {First(table)}.");
        var (name, column) = (tables[0].Name, tables[0].Columns.FirstOrDefault(c => c.Kind == ColumnKind.Numbers)?.Title ?? tables[0].Columns[0].Title);
        about.Append($" For example: values = [row[{Quoted(column)}] for row in tables[{Quoted(name)}]]"); // without it, Qwen3 1.7B typed ninety numbers into its program
        return tool with { Hint = about.ToString() };

        static string First(Table table)
        {
            using var row = new MemoryStream();
            using (var json = new Utf8JsonWriter(row, Plain)) Row(json, table, Enumerable.Range(0, table.Count).First(r => !table.IsTotal(r)), 40);
            var text = Encoding.UTF8.GetString(row.ToArray());
            return text.Length > 800 ? text[..800] + "..." : text; // a table can have 200 columns
        }
    }

    static readonly JsonWriterOptions Plain = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>In single quotes: a model has to escape the others in its call, and then it escapes more than those.</summary>
    static string Quoted(string text) => $"'{text.Replace("\\", "\\\\").Replace("'", "\\'")}'";

    static void Row(Utf8JsonWriter json, Table table, int row, int longest = int.MaxValue)
    {
        json.WriteStartObject();
        for (var c = 0; c < table.Columns.Count; c++)
        {
            var column = table.Columns[c];
            if (column.Kind == ColumnKind.Numbers && table.Number(row, c, out var number, out _, out _)) json.WriteNumber(column.Title, number);
            else if (column.Kind == ColumnKind.Days && !column.Unsure && table.Day(row, c, out var day)) json.WriteString(column.Title, day.ToString(day.TimeOfDay == default ? "yyyy-MM-dd" : "yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture));
            else if (table[row, c] is var text && text.Length == 0) json.WriteNull(column.Title);
            else json.WriteString(column.Title, text.Length > longest ? text[..longest] + "..." : text);
        }
        json.WriteEndObject();
    }

    /// <summary>The tables for a program: numbers as numbers, days as 2026-12-31, without the rows that only add up others. Null: there are none, or they are too long.</summary>
    /// <param name="pause">See <see cref="Table.OfAsync"/>.</param>
    public static async Task<string?> RowsAsync(IReadOnlyList<Table> tables, Func<ValueTask> pause)
    {
        if (tables.Count == 0) return null;
        using var all = new MemoryStream();
        using (var json = new Utf8JsonWriter(all, Plain))
        {
            json.WriteStartObject();
            foreach (var table in tables.Take(MostTables))
            {
                json.WriteStartArray(table.Name);
                for (var row = 0; row < table.Count; row++)
                {
                    if (!table.IsTotal(row)) Row(json, table, row);
                    if (all.Length + json.BytesPending > LongestTables) return null;
                    if (row % 50 == 0) await pause();
                }
                json.WriteEndArray();
            }
            json.WriteEndObject();
        }
        return Encoding.UTF8.GetString(all.ToArray());
    }

    /// <summary>What an assistant has, with the tables for its programs.</summary>
    public static IToolBox With(IToolBox others, ICodeRunner runner, IReadOnlyList<Table> tables, Func<ValueTask> pause) => tables.Count == 0 ? others : new Box(others, runner, tables, pause);

    sealed class Box(IToolBox others, ICodeRunner runner, IReadOnlyList<Table> tables, Func<ValueTask> pause) : IToolBox
    {
        public Task<IReadOnlyList<ToolInfo>> ListAsync(IReadOnlyCollection<string>? only = null) => others.ListAsync(only);

        public async Task<ToolResult> UseAsync(string name, string arguments, CancellationToken stop)
        {
            if (name != Name) return await others.UseAsync(name, arguments, stop);
            var rows = await RowsAsync(tables, pause);
            var result = await CodeTool.UseAsync(runner, arguments, rows, stop);
            return rows is null ? result with { Text = result.Text + "\n(The tables are too long for a program, so it did not get them.)" } : result;
        }
    }

    /// <summary>Does what a model asks for.</summary>
    public static async Task<ToolResult> UseAsync(ICodeRunner runner, string arguments, string? tables, CancellationToken stop)
    {
        try
        {
            using var json = JsonDocument.Parse(arguments);
            var code = json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty("code", out var given) ? given.ToString().Trim() : "";
            if (code.Length == 0) return new("'code' is missing: the program to run.", Failed: true);
            code = Bare(code);
            var result = await runner.RunAsync(LanguageOf(code), code, tables, stop);
            var seen = result.Files is { Count: > 0 } files ? $"(The user now sees: {string.Join(", ", files.Select(f => f.Name))})" : "";
            return new(result.Text.Length > 0 && seen.Length > 0 ? $"{result.Text}\n{seen}" : result.Text + seen, result.Failed, Files: result.Files);
        }
        catch (JsonException ex) { return new(ex.Message, Failed: true); }
        catch (Exception ex) when (!stop.IsCancellationRequested) { return new("The program could not be run. " + ex.Message, Failed: true); }
    }

    /// <summary>Models write Python unless they are told otherwise, and some write JavaScript then as well. The two hardly look alike.</summary>
    public static CodeLanguage LanguageOf(string code) => JavaScript().Count(code) > Python().Count(code) ? CodeLanguage.JavaScript : CodeLanguage.Python;

    [GeneratedRegex(@"^\s*(const|let|var|function|async function|\}|//)(\s|$|\()|console\.\w+\(|=>|;\s*$|===|\bnew [A-Z]|\)\s*\{|\b(undefined|null|Math\.\w+)\b", RegexOptions.Multiline)] private static partial Regex JavaScript();
    [GeneratedRegex(@"^\s*(def|class|import|from|for|while|if|elif|else|try|except|with)\b[^{]*:\s*(#.*)?$|^\s*(import|from)\s+\w[\w.]*(\s+import\b.*|\s+as\s+\w+)?\s*$|\bprint\(|^\s*#|\b(None|True|False|elif|not in|lambda|len\(|range\()", RegexOptions.Multiline)] private static partial Regex Python();

    /// <summary>Runs JavaScript right here. Never in a process that has anything else to do.</summary>
    public static CodeResult Run(string code, string? tables = null)
    {
        code = Bare(code);
        if (code.Length == 0) return new("'code' is missing: the program to run.", Failed: true);
        if (code.Length > LongestCode) return new($"The program is too long: {code.Length:N0} characters, {LongestCode:N0} at most.", Failed: true);
        var printed = new StringBuilder();
        try
        {
            var engine = new Engine(options =>
            {
                options.LimitMemory(Memory + 40L * (tables?.Length ?? 0)); // all that it ever asks for, also what it has given back
                options.TimeoutInterval(Longest);
                options.LimitRecursion(400);
                options.MaxArraySize(5_000_000);
                options.RegexTimeoutInterval(TimeSpan.FromSeconds(2));
                options.Culture(CultureInfo.InvariantCulture);
                options.LocalTimeZone(TimeZoneInfo.Utc); // Qwen3 1.7B counts days as (end - start) / 86,400,000: between March and October one hour is missing, and with it a day
            });
            var console = new JsObject(engine);
            foreach (var way in (string[])["log", "info", "warn", "error", "debug", "table", "dir"])
                console.Set(way, new ClrFunction(engine, way, (_, said) => { Print(string.Join(' ', said.Select(one => Shown(engine, one)))); return JsValue.Undefined; }));
            engine.SetValue("console", console);
            engine.SetValue("print", console.Get("log"));
            if (tables is not null) engine.SetValue("tables", new Jint.Native.Json.JsonParser(engine).Parse(tables));
            var last = Evaluate(engine, code).UnwrapIfPromise();
            if (!last.IsUndefined() && !last.IsNull() && last is not Jint.Native.Function.Function && (printed.Length == 0 || !last.IsObject())) Print(printed.Length == 0 ? Shown(engine, last) : $"(result) {Shown(engine, last)}");
            return new(printed.Length == 0 ? "The program ran to its end and printed nothing. Print the result with console.log()." : printed.ToString().TrimEnd());
        }
        catch (Exception ex) when (Reason(ex, code) is { } reason) { return new((printed.Length == 0 ? "" : $"{printed.ToString().TrimEnd()}\n") + reason, Failed: true); }

        void Print(string line)
        {
            if (printed.Length >= MostPrinted) return;
            printed.Append(line.Length > MostPrinted - printed.Length ? line[..(MostPrinted - printed.Length)] : line).Append('\n');
            if (printed.Length >= MostPrinted) printed.Append("(more was printed, and left out)");
        }
    }

    /// <summary>It is read as a whole before any of it runs. What only a function may have (a "return" or "await" outside of everything, as models like to write) gets one around it, in the same line, so that errors name the right one.</summary>
    static JsValue Evaluate(Engine engine, string code)
    {
        try { return Whole(engine, code); }
        catch (ScriptPreparationException) when (Stray().IsMatch(code))
        {
            try { return Whole(engine, Stray().Replace(code, "")); }
            catch (ScriptPreparationException) { return Whole(engine, code); } // that was not it: the first error is the one to tell
        }
    }

    /// <summary>a["b"]\.map(...): written inside JSON, where the quotes before it have such a sign (Qwen3 1.7B, seven times in a row). It is only taken away from what cannot be read with it.</summary>
    [GeneratedRegex(@"(?<=[\])\w'""])\\(?=[.\[(),;])")] private static partial Regex Stray();

    static JsValue Whole(Engine engine, string code)
    {
        try { return engine.Evaluate(Engine.PrepareScript(code)); }
        catch (ScriptPreparationException) when (code.Contains("await") || code.Contains("return"))
        {
            Prepared<Acornima.Ast.Script> within;
            try { within = Engine.PrepareScript($"(async () => {{{code}\n}})()"); }
            catch (ScriptPreparationException) { throw Broken(code); }
            return engine.Evaluate(within);
        }

        static Exception Broken(string code)
        {
            try { Engine.PrepareScript(code); return new InvalidOperationException(); }
            catch (ScriptPreparationException ex) { return ex; }
        }
    }

    static string? Reason(Exception ex, string code) => ex switch
    {
        JavaScriptException wrong => $"Error{(wrong.Location.Start.Line is > 0 and var line ? $" in line {line}" : "")}: {wrong.Message}",
        PromiseRejectedException wrong => $"Error{(wrong.RejectedValue is Jint.Native.Object.ObjectInstance error && LineIn().Match(error.Get("stack").ToString()) is { Success: true } at ? $" in line {at.Groups[1].Value}" : "")}: {(wrong.RejectedValue is Jint.Native.Object.ObjectInstance said && said.Get("message") is { } message && !message.IsUndefined() ? message : wrong.RejectedValue)}",
        ScriptPreparationException { InnerException: Acornima.ParseErrorException wrong } => $"Error in line {wrong.LineNumber}: {wrong.Description}{Place(code, wrong.LineNumber, wrong.Column)}",
        ScriptPreparationException => Broke.Text, // nested too deep
        RegexMatchTimeoutException => "The program was stopped: a regular expression took too long.",
        TimeoutException => TooLong.Text,
        RecursionDepthOverflowException or InsufficientExecutionStackException or MemoryLimitExceededException => Broke.Text,
        OperationCanceledException => null,
        _ => $"The program could not be run: {ex.Message}", // Acornima and Jint have some more, all of them about the program
    };

    /// <summary>What stands where it cannot be read: models send the same program again when they only learn the line.</summary>
    static string Place(string code, int line, int column) => code.Split('\n') is var lines && line > 0 && line <= lines.Length && column >= 0 && column < lines[line - 1].Length && lines[line - 1][column..].Trim() is { Length: > 0 } rest
        ? $" It is here: {(rest.Length > 40 ? rest[..40] : rest)}" : "";

    [GeneratedRegex(@":(\d+):\d+")] private static partial Regex LineIn();

    /// <summary>As people read it: texts as they are, everything else as JSON.</summary>
    static string Shown(Engine engine, JsValue value)
    {
        if (!value.IsObject()) return value.ToString();
        if (value is JsError or Jint.Native.Function.Function or JsDate or JsRegExp) return value.ToString();
        try
        {
            var plain = value is JsMap or JsSet ? engine.Invoke(engine.Evaluate("x => [...x]"), value) : value;
            return new Jint.Native.Json.JsonSerializer(engine).Serialize(plain).ToString();
        }
        catch (JavaScriptException) { return value.ToString(); } // it contains itself
    }

    /// <summary>Without the marks of Markdown around it.</summary>
    public static string Bare(string code)
    {
        code = code.Trim();
        var end = code.IndexOf('\n');
        if (!code.StartsWith("```") || end < 0) return code;
        code = code[(end + 1)..];
        return (code.LastIndexOf("```", StringComparison.Ordinal) is > -1 and var last ? code[..last] : code).Trim();
    }
}
