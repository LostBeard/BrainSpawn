using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using BrainSpawn.Brain;
using BrainSpawn.Brain.Python;

namespace BrainSpawn.Server;

/// <summary>A program in a process of its own, which is ended when it takes too long or too much. That process is this app once more, started with <see cref="Argument"/>.</summary>
/// <param name="program">What to start.</param>
/// <param name="python">The file with Python (<see cref="PythonPack"/>).</param>
/// <param name="kept">Where Python is kept in the language of this processor (<see cref="PythonHost"/>).</param>
public sealed class CodeProcess(string program, string python, string kept) : ICodeRunner
{
    public const string Argument = "--run-code";
    public string Program => program;
    const long MostMemory = 700_000_000; // with .NET itself
    static readonly TimeSpan Start = TimeSpan.FromSeconds(90); // the first time, Python is translated for this processor: 4 seconds on a laptop of 2016

    /// <summary>What the process does: it reads the program, runs it, and says what came of it.</summary>
    /// <param name="arguments">Nothing for JavaScript. For Python its two files.</param>
    public static int Serve(string[] arguments, Stream input, Stream output)
    {
        using var reader = new StreamReader(input, new UTF8Encoding(false));
        var tables = int.TryParse(reader.ReadLine(), out var length) && length > 0 ? new char[length] : null; // in front of the program, with their length in the first line
        if (tables is not null) reader.ReadBlock(tables);
        var code = reader.ReadToEnd();
        var result = CodeTool.Broke;
        var thread = new Thread(() =>
        {
            var given = tables is null ? null : new string(tables);
            if (arguments is not [var python, var kept]) { result = CodeTool.Run(code, given); return; }
            try
            {
                using var host = PythonHost.Open(python, kept);
                Ready(output);
                result = host.Run(code, given);
            }
            catch (Exception ex) { result = new("Python could not be started. " + ex.Message, Failed: true); }
        }, 16 * 1024 * 1024);
        thread.Start();
        thread.Join();
        output.Write(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(result, CodeJson.Default.CodeResult));
        output.Flush();
        return 0;
    }

    /// <summary>From now on it is the program that takes the time.</summary>
    static void Ready(Stream output) { output.WriteByte((byte)'!'); output.Flush(); }

    public async Task<CodeResult> RunAsync(CodeLanguage language, string code, string? tables, CancellationToken stop)
    {
        if (code.Length > CodeTool.LongestCode) return new($"The program is too long: {code.Length:N0} characters, {CodeTool.LongestCode:N0} at most.", Failed: true);
        var utf8 = new UTF8Encoding(false);
        var start = new ProcessStartInfo(program) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardInputEncoding = utf8, StandardOutputEncoding = utf8 };
        foreach (var argument in language == CodeLanguage.Python ? (string[])[Argument, python, kept] : [Argument]) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new IOException("The program could not be started.");
        try
        {
            try { process.PriorityClass = ProcessPriorityClass.BelowNormal; } catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { }
            var clock = Stopwatch.StartNew();
            var ready = language == CodeLanguage.JavaScript;
            var (said, wrong) = (SaidAsync(), process.StandardError.ReadToEndAsync(stop));
            try
            {
                await process.StandardInput.WriteAsync($"{tables?.Length ?? 0}\n{tables}{code}".AsMemory(), stop);
                process.StandardInput.Close();
            }
            catch (IOException) { } // it has ended already
            while (!process.HasExited)
            {
                if (clock.Elapsed > (Volatile.Read(ref ready) ? CodeTool.Patience(tables) : Start)) return CodeTool.TooLong;
                process.Refresh();
                try { if (process.WorkingSet64 > MostMemory) return CodeTool.Broke; } catch (InvalidOperationException) { } // it has ended meanwhile
                await Task.Delay(25, stop);
            }
            await wrong;
            try { return System.Text.Json.JsonSerializer.Deserialize(await said, CodeJson.Default.CodeResult) ?? CodeTool.Broke; }
            catch (System.Text.Json.JsonException) { return CodeTool.Broke; } // it ended in the middle

            async Task<string> SaidAsync()
            {
                var first = new char[1];
                if (await process.StandardOutput.ReadAsync(first, stop) == 0) return "";
                if (first[0] != '!') return first[0] + await process.StandardOutput.ReadToEndAsync(stop);
                clock.Restart();
                Volatile.Write(ref ready, true);
                return await process.StandardOutput.ReadToEndAsync(stop);
            }
        }
        finally { try { process.Kill(entireProcessTree: true); } catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { } }
    }
}
