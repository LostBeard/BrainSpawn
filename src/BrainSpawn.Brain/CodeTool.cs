using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Jint;
using Jint.Native;
using Jint.Native.Json;
using Jint.Runtime;
using Jint.Runtime.Interop;

namespace BrainSpawn.Brain;

/// <summary>What a program has printed, or why it did not get to its end.</summary>
public sealed record CodeResult(string Text, bool Failed = false);

/// <summary>Runs a program away from everything else, where it can be ended at any moment.</summary>
public interface ICodeRunner
{
    /// <summary>Throws only when it was stopped.</summary>
    Task<CodeResult> RunAsync(string code, CancellationToken stop);
}

/// <summary>
/// A model writes a small program and reads what it prints. The language is JavaScript, because its interpreter (Jint) is .NET through and through: it has no files, no network and
/// no page to give away, on the desktop and in a browser alike. It does not hold against everything, though: some programs take their whole process down (stack overflow), and one
/// huge multiplication does not look at the clock. So <see cref="Run"/> is only called in a worker (browser) or a process of its own (desktop), see <see cref="ICodeRunner"/>.
/// </summary>
public static partial class CodeTool
{
    public const string Name = "run_code";

    public static readonly ToolInfo Info = new(Name, "Run code", "Runs a small JavaScript program and returns what it prints. The program can't reach files, the internet or this app.",
        """{"type":"object","properties":{"code":{"type":"string","description":"JavaScript. Print each result with console.log()"}},"required":["code"]}""",
        Hint: "Use it for anything with many steps: counting letters or words, sums of many numbers, dates and days of the week, sorting, statistics, or to check code. Write every function that the program needs.");

    /// <summary>Smaller models (in bytes) rather lose by it. Qwen3 0.6B printed the numbers of the question instead of calculating with them: 1 of 8 right with the tool, 3 without. Qwen3 1.7B: 6 with, 4 without (2027-01-01, CodeModelTests).</summary>
    public const long Programs = 1_000_000_000;

    /// <summary>How long a program may compute.</summary>
    public static readonly TimeSpan Longest = TimeSpan.FromSeconds(10);

    /// <summary>After that, whoever has started it ends it from outside.</summary>
    public static readonly TimeSpan Patience = Longest + TimeSpan.FromSeconds(5);

    /// <summary>Of a program, in characters.</summary>
    public const int LongestCode = 100_000;

    const int MostPrinted = 20_000; // more than any model is told of it (Tools.LongestResult)
    const long Memory = 128_000_000;

    public static readonly CodeResult TooLong = new($"The program was stopped: it did not end within {Longest.TotalSeconds:0} seconds.", Failed: true);
    public static readonly CodeResult Broke = new("The program was stopped: it called itself without end, or needed too much memory.", Failed: true);

    /// <summary>Runs it right here. Never in a process that has anything else to do.</summary>
    public static CodeResult Run(string code)
    {
        code = Bare(code);
        if (code.Length == 0) return new("'code' is missing: the program to run.", Failed: true);
        if (code.Length > LongestCode) return new($"The program is too long: {code.Length:N0} characters, {LongestCode:N0} at most.", Failed: true);
        var printed = new StringBuilder();
        try
        {
            var engine = new Engine(options =>
            {
                options.LimitMemory(Memory);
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
            var last = Evaluate(engine, code).UnwrapIfPromise();
            if (!last.IsUndefined() && !last.IsNull() && last is not Jint.Native.Function.Function && (printed.Length == 0 || !last.IsObject())) Print(printed.Length == 0 ? Shown(engine, last) : $"(result) {Shown(engine, last)}");
            return new(printed.Length == 0 ? "The program ran to its end and printed nothing. Print the result with console.log()." : printed.ToString().TrimEnd());
        }
        catch (Exception ex) when (Reason(ex) is { } reason) { return new((printed.Length == 0 ? "" : $"{printed.ToString().TrimEnd()}\n") + reason, Failed: true); }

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

    static string? Reason(Exception ex) => ex switch
    {
        JavaScriptException wrong => $"Error{(wrong.Location.Start.Line is > 0 and var line ? $" in line {line}" : "")}: {wrong.Message}",
        PromiseRejectedException wrong => $"Error{(wrong.RejectedValue is Jint.Native.Object.ObjectInstance error && LineIn().Match(error.Get("stack").ToString()) is { Success: true } at ? $" in line {at.Groups[1].Value}" : "")}: {(wrong.RejectedValue is Jint.Native.Object.ObjectInstance said && said.Get("message") is { } message && !message.IsUndefined() ? message : wrong.RejectedValue)}",
        ScriptPreparationException { InnerException: Acornima.ParseErrorException wrong } => $"Error in line {wrong.LineNumber}: {wrong.Description} The program has to be JavaScript.",
        ScriptPreparationException => Broke.Text, // nested too deep
        RegexMatchTimeoutException => "The program was stopped: a regular expression took too long.",
        TimeoutException => TooLong.Text,
        RecursionDepthOverflowException or InsufficientExecutionStackException or MemoryLimitExceededException => Broke.Text,
        OperationCanceledException => null,
        _ => $"The program could not be run: {ex.Message}", // Acornima and Jint have some more, all of them about the program
    };

    [GeneratedRegex(@":(\d+):\d+")] private static partial Regex LineIn();

    /// <summary>As people read it: texts as they are, everything else as JSON.</summary>
    static string Shown(Engine engine, JsValue value)
    {
        if (!value.IsObject()) return value.ToString();
        if (value is JsError or Jint.Native.Function.Function or JsDate or JsRegExp) return value.ToString();
        try
        {
            var plain = value is JsMap or JsSet ? engine.Invoke(engine.Evaluate("x => [...x]"), value) : value;
            return new JsonSerializer(engine).Serialize(plain).ToString();
        }
        catch (JavaScriptException) { return value.ToString(); } // it contains itself
    }

    /// <summary>Without the marks of Markdown around it.</summary>
    static string Bare(string code)
    {
        code = code.Trim();
        var end = code.IndexOf('\n');
        if (!code.StartsWith("```") || end < 0) return code;
        code = code[(end + 1)..];
        return (code.LastIndexOf("```", StringComparison.Ordinal) is > -1 and var last ? code[..last] : code).Trim();
    }
}

/// <summary>A program in a process of its own, which is ended when it takes too long or too much. That process is this app once more, started with <see cref="Argument"/>.</summary>
/// <param name="program">What to start.</param>
public sealed class CodeProcess(string program, params string[] arguments) : ICodeRunner
{
    public const string Argument = "--run-code";
    const long MostMemory = 700_000_000; // with .NET itself

    /// <summary>What the process does: it reads the program, runs it, and says what came of it.</summary>
    public static int Serve(Stream input, Stream output)
    {
        using var reader = new StreamReader(input, new UTF8Encoding(false));
        var code = reader.ReadToEnd();
        var result = CodeTool.Broke;
        var thread = new Thread(() => result = CodeTool.Run(code), 16 * 1024 * 1024);
        thread.Start();
        thread.Join();
        output.Write(Encoding.UTF8.GetBytes((result.Failed ? "-" : "+") + result.Text));
        output.Flush();
        return 0;
    }

    public async Task<CodeResult> RunAsync(string code, CancellationToken stop)
    {
        if (code.Length > CodeTool.LongestCode) return new($"The program is too long: {code.Length:N0} characters, {CodeTool.LongestCode:N0} at most.", Failed: true);
        var utf8 = new UTF8Encoding(false);
        var start = new ProcessStartInfo(program) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardInputEncoding = utf8, StandardOutputEncoding = utf8 };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new IOException("The program could not be started.");
        try
        {
            try { process.PriorityClass = ProcessPriorityClass.BelowNormal; } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            var (said, wrong) = (process.StandardOutput.ReadToEndAsync(stop), process.StandardError.ReadToEndAsync(stop));
            try
            {
                await process.StandardInput.WriteAsync(code.AsMemory(), stop);
                process.StandardInput.Close();
            }
            catch (IOException) { } // it has ended already
            var clock = Stopwatch.StartNew();
            while (!process.HasExited)
            {
                if (clock.Elapsed > CodeTool.Patience) return CodeTool.TooLong;
                process.Refresh();
                try { if (process.WorkingSet64 > MostMemory) return CodeTool.Broke; } catch (InvalidOperationException) { } // it has ended meanwhile
                await Task.Delay(25, stop);
            }
            await wrong;
            return await said is { Length: > 0 } text && text[0] is '+' or '-' ? new(text[1..], text[0] == '-') : CodeTool.Broke;
        }
        finally { try { process.Kill(entireProcessTree: true); } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { } }
    }
}
