using System.Diagnostics;
using BrainSpawn.Brain;
using Microsoft.Playwright;
using Xunit.Abstractions;

namespace BrainSpawn.Server.Tests;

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
            var start = ClaudeCode.Command(program!, work, "http://127.0.0.1:11434", "hf.co/Some-One/a_model.GGUF:Q4_K_M");
            start.CreateNoWindow = true;
            using var run = Process.Start(start)!;
            try { await run.WaitForExitAsync(new CancellationTokenSource(20_000).Token); }
            finally { if (!run.HasExited) run.Kill(true); } // it would keep the folder, and whoever reads what the tests say
            Assert.Equal([work, "--model \"hf.co/Some-One/a_model.GGUF:Q4_K_M\"", "http://127.0.0.1:11434", "hf.co/Some-One/a_model.GGUF:Q4_K_M", "hf.co/Some-One/a_model.GGUF:Q4_K_M", "[]", "[]"], (await File.ReadAllLinesAsync(told)).Select(l => l.TrimEnd()));
            foreach (var bad in new[] { "", "a b", "a\" & calc \"", "a%PATH%", "a\nb", "a^b" }) Assert.Throws<ArgumentException>(() => ClaudeCode.Command(program!, work, "http://127.0.0.1:11434", bad));
        }
        finally { Directory.Delete(folder, true); }
    }

    [WindowFact]
    public async Task The_settings_offer_it_when_it_is_there()
    {
        var desktop = new ServerRig.Desktop();
        desktop.HasClaudeCode("http://127.0.0.1:11434");
        const string Small = "qwen3:0.6b-q8_0", Large = "qwen3:4b-q4_k_m";
        await using var app = await ToyWindow.OpenAsync(output, "settings", desktop: desktop, instead: state => state with { Models = [.. state.Models.Where(m => m.Name is not (Small or Large)), new(Small, 600_000_000, true, true), new(Large, 2_500_000_000, true, true)] });
        var (model, start) = (app.Page.Locator("#claude-code-model"), app.Page.Locator("#claude-code-start"));
        await Assertions.Expect(model).ToHaveValueAsync(Large); // the best there is
        await Assertions.Expect(model.Locator("option")).ToHaveCountAsync(2); // the toy has never learned to use tools
        await start.ScrollIntoViewIfNeededAsync();
        await app.ShotAsync("claude-code");
        await start.ClickAsync();
        await model.SelectOptionAsync(Small);
        await start.ClickAsync();
        for (var i = 0; desktop.Coding.Count < 2 && i < 100; i++) await Task.Delay(50);
        Assert.Equal([Large, Small], desktop.Coding);
        app.AssertClean();
    }
}
