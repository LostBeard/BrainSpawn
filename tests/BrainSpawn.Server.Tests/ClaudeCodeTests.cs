using System.Diagnostics;
using BrainSpawn.Brain;
using Microsoft.Playwright;
using Xunit.Abstractions;

namespace BrainSpawn.Server.Tests;

/// <summary>Needs Claude Code itself, a real model and minutes: BRAINSPAWN_CLAUDE=1.</summary>
public sealed class ClaudeFactAttribute : FactAttribute
{
    public ClaudeFactAttribute() { if (Environment.GetEnvironmentVariable("BRAINSPAWN_CLAUDE") is not "1" || ModelsFactAttribute.Folder is not { Length: > 0 } || ClaudeCode.Find() is null) Skip = "Needs Claude Code, BRAINSPAWN_TEST_MODELS and BRAINSPAWN_CLAUDE=1"; }
}

/// <summary>Claude Code on a model of this computer.</summary>
public sealed class ClaudeCodeTests(ITestOutputHelper output)
{
    /// <summary>A real console program in its place writes down what it was told.</summary>
    [Fact]
    public async Task It_is_started_in_the_folder_with_our_address_and_model()
    {
        if (!OperatingSystem.IsWindows()) return;
        var folder = Directory.CreateTempSubdirectory("brain spawn & code ").FullName; // names that a command line could trip over
        try
        {
            var (bin, work, told) = (Directory.CreateDirectory(Path.Combine(folder, "bin")).FullName, Directory.CreateDirectory(Path.Combine(folder, "my work")).FullName, Path.Combine(folder, "told.txt"));
            string? Variable(string name) => name == "PATH" ? $"not a folder;{bin}" : null;
            Assert.Null(ClaudeCode.Find(Variable));
            File.WriteAllText(Path.Combine(bin, "claude.cmd"), """
                @setlocal EnableDelayedExpansion
                @(echo !CD!& echo %*& echo !ANTHROPIC_BASE_URL!& echo !ANTHROPIC_MODEL!& echo !ANTHROPIC_DEFAULT_HAIKU_MODEL!& echo [!ANTHROPIC_API_KEY!]& echo [!CLAUDECODE!]) > "%~dp0..\told.txt"
                @exit
                """.ReplaceLineEndings("\r\n"));
            var program = ClaudeCode.Find(Variable);
            Assert.Equal(Path.Combine(bin, "claude.cmd"), program);
            var start = ClaudeCode.Command(program!, work, "http://127.0.0.1:11434", "hf.co/Some-One/a_model.GGUF:Q4_K_M", 40_960);
            Assert.Equal(("40960", "5120"), (start.Environment["CLAUDE_CODE_MAX_CONTEXT_TOKENS"], start.Environment["CLAUDE_CODE_MAX_OUTPUT_TOKENS"]));
            start.CreateNoWindow = true;
            using var run = Process.Start(start)!;
            try { await run.WaitForExitAsync(new CancellationTokenSource(20_000).Token); }
            finally { if (!run.HasExited) run.Kill(true); } // it would keep the folder, and whoever reads what the tests say
            Assert.Equal([work, "--model \"hf.co/Some-One/a_model.GGUF:Q4_K_M\"", "http://127.0.0.1:11434", "hf.co/Some-One/a_model.GGUF:Q4_K_M", "hf.co/Some-One/a_model.GGUF:Q4_K_M", "[]", "[]"], (await File.ReadAllLinesAsync(told)).Select(l => l.TrimEnd()));
            foreach (var bad in new[] { "", "a b", "a\" & calc \"", "a%PATH%", "a\nb", "a^b" }) Assert.Throws<ArgumentException>(() => ClaudeCode.Command(program!, work, "http://127.0.0.1:11434", bad));
        }
        finally { Directory.Delete(folder, true); }
    }

    /// <summary>The real program, told the same as in the window, asks once and ends. It has settings of its own here, so that nothing of the user's is read or changed.</summary>
    [ClaudeFact]
    public async Task The_real_one_gets_its_answer_from_our_model()
    {
        var folder = Directory.CreateTempSubdirectory("brainspawn-claude-").FullName;
        var model = Environment.GetEnvironmentVariable("BRAINSPAWN_MODEL") is { Length: > 0 } name ? name : "qwen3:0.6b-q8_0";
        void Log(string line) { try { output.WriteLine(line); } catch (InvalidOperationException) { } }
        await using var brain = new NativeBrain(ModelsFactAttribute.Folder!, Log, Environment.GetEnvironmentVariable("BRAINSPAWN_DEVICE")) { LongestChat = 32_768 };
        await using var api = await ApiServer.StartAsync(brain, ApiTests.FreePort());
        var told = ClaudeCode.Command(ClaudeCode.Find()!, folder, api.Address, model, 32_768);
        var start = new ProcessStartInfo(ClaudeCode.Find()!, ["-p", "What is the capital of France? Answer in one word.", "--model", model, "--output-format", "json"]) { WorkingDirectory = folder, UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        start.Environment.Clear();
        foreach (var (key, value) in told.Environment) if (!key.StartsWith("CLAUDE", StringComparison.OrdinalIgnoreCase) || key.StartsWith("CLAUDE_CODE_MAX_") || key.StartsWith("CLAUDE_STREAM_") || key == "CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC") start.Environment[key] = value;
        start.Environment["CLAUDE_CONFIG_DIR"] = Path.Combine(folder, "settings");
        var clock = Stopwatch.StartNew();
        using var run = Process.Start(start)!;
        run.StandardInput.Close();
        var (said, wrong) = (run.StandardOutput.ReadToEndAsync(), run.StandardError.ReadToEndAsync());
        try { await run.WaitForExitAsync(new CancellationTokenSource(TimeSpan.FromMinutes(50)).Token); }
        finally { if (!run.HasExited) run.Kill(true); }
        output.WriteLine($"{clock.Elapsed.TotalSeconds:0} s, {run.ExitCode}: {await said} {await wrong}");
        Assert.Equal(0, run.ExitCode);
        using var answer = System.Text.Json.JsonDocument.Parse(await said);
        Assert.Contains("Paris", answer.RootElement.GetProperty("result").GetString());
    }

    [WindowFact]
    public async Task The_settings_offer_it_when_it_is_there()
    {
        var desktop = new ServerRig.Desktop();
        desktop.HasClaudeCode("http://127.0.0.1:11434");
        const string Small = "qwen3:0.6b-q8_0", Large = "qwen3:4b-q4_k_m";
        await using var app = await ToyWindow.OpenAsync(output, "settings", desktop: desktop, instead: state => state with { Models = [.. state.Models.Where(m => m.Name is not (Small or Large)), new(Small, 600_000_000, true, true, Chat: 8192), new(Large, 2_500_000_000, true, true, Chat: 32_768)] });
        var (model, start) = (app.Page.Locator("#claude-code-model"), app.Page.Locator("#claude-code-start"));
        await Assertions.Expect(model).ToHaveValueAsync(Large); // the best there is
        await Assertions.Expect(model.Locator("option")).ToHaveCountAsync(2); // the toy has never learned to use tools
        await start.ScrollIntoViewIfNeededAsync();
        await app.ShotAsync("claude-code");
        await start.ClickAsync();
        await Assertions.Expect(app.Page.Locator("#claude-code-short")).ToHaveCountAsync(0);
        await model.SelectOptionAsync(Small);
        await Assertions.Expect(app.Page.Locator("#claude-code-short")).ToContainTextAsync("can see 8,192 tokens of a chat here. That's too short");
        await app.ShotAsync("claude-code-short");
        await start.ClickAsync();
        for (var i = 0; desktop.Coding.Count < 2 && i < 100; i++) await Task.Delay(50);
        Assert.Equal([Large + " 32768", Small + " 8192"], desktop.Coding);
        app.AssertClean();
    }
}
