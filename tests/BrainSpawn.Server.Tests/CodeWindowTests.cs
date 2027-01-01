using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using BrainSpawn.Brain;
using Microsoft.Playwright;
using Xunit.Abstractions;

namespace BrainSpawn.Server.Tests;

/// <summary>An assistant calculates with a table of the chat, with a real model, in the window of the desktop app. BRAINSPAWN_MODEL: which one.</summary>
public class CodeWindowTests(ITestOutputHelper output)
{
    /// <summary>The window runs the programs for tables itself. This one only has to exist, or the tool is not offered.</summary>
    sealed class Never : ICodeRunner { public Task<CodeResult> RunAsync(CodeLanguage language, string code, string? tables, CancellationToken stop) => throw new InvalidOperationException("The program got no tables."); }

    [ModelsFact]
    public async Task A_program_works_out_what_the_table_tool_cannot()
    {
        var folder = Directory.CreateTempSubdirectory("brainspawn-code-").FullName;
        try
        {
            void Log(string line) { try { output.WriteLine(line); } catch (InvalidOperationException) { } } // the test is over
            var model = Environment.GetEnvironmentVariable("BRAINSPAWN_MODEL") is { Length: > 0 } name ? name : "qwen3:1.7b-q8_0";
            var id = new string('c', 32);
            Directory.CreateDirectory(Path.Combine(folder, "assistants"));
            await File.WriteAllTextAsync(Path.Combine(folder, "assistants", id + ".json"), JsonSerializer.Serialize(new { id, name = "Cody", about = "", model,
                choices = new { instructions = "Use run_code for every calculation. Answer in one sentence.", temperature = 0 }, tools = new[] { CodeTool.Name }, permission = "AskWhenRisky" }));

            var (rows, amounts) = (new StringBuilder("Day,Amount\n"), new List<decimal>());
            for (var (day, i) = (new DateTime(2026, 1, 1), 0); i < 91; i++, day = day.AddDays(1))
            {
                var amount = 100 + i * 37 % 91 * (i % 3) + 0.5m;
                amounts.Add(amount);
                rows.Append(CultureInfo.InvariantCulture, $"{day:yyyy-MM-dd},{amount}\n");
            }
            var higher = amounts.Zip(amounts.Skip(1)).Count(pair => pair.Second > pair.First).ToString(CultureInfo.InvariantCulture);

            await using var brain = new NativeBrain(ModelsFactAttribute.Folder!, Log, Environment.GetEnvironmentVariable("BRAINSPAWN_DEVICE"), () => []) { LongestChat = 4096 };
            await using var people = new AssistantsHost(folder, Log) { Code = new Never() };
            await using var server = await AppServer.StartAsync(WindowFactAttribute.Web, new DataFolder(folder), new ServerRig.Desktop(), brain: brain, assistants: people);
            using var playwright = await Playwright.CreateAsync();
            await using var browser = await playwright.Chromium.LaunchAsync(new() { Channel = "chromium" });
            var page = await (await browser.NewContextAsync(new() { ColorScheme = ColorScheme.Dark, ViewportSize = new() { Width = 1280, Height = 860 } })).NewPageAsync();
            await page.GotoAsync(server.WindowAddress);
            await page.Locator(".shell").WaitForAsync(new() { Timeout = 60_000 });
            await page.EvaluateAsync("location.hash = '#/assistants'");
            await page.GetByRole(AriaRole.Button, new() { Name = "Chat with Cody" }).ClickAsync();
            await page.Locator("#add-files").SetInputFilesAsync(new FilePayload { Name = "sales.csv", MimeType = "text/csv", Buffer = Encoding.UTF8.GetBytes(rows.ToString()) });
            await Assertions.Expect(page.Locator("#files .file:not(#reading-file)")).ToHaveCountAsync(1);
            var clock = Stopwatch.StartNew();
            await page.Locator("#composer").FillAsync("On how many days was the amount higher than on the day before?");
            await page.Locator("#composer").PressAsync("Enter");
            await Assertions.Expect(page.Locator("#again")).ToBeVisibleAsync(new() { Timeout = 900_000 });
            foreach (var step in await page.Locator(".step").AllAsync())
            {
                await step.Locator("summary").ClickAsync();
                output.WriteLine("STEP: " + (await step.InnerTextAsync()).ReplaceLineEndings("\n      "));
            }
            var answer = await page.Locator(".message.assistant > .prose").Last.InnerTextAsync();
            output.WriteLine($"ANSWER after {clock.Elapsed.TotalSeconds:0} s: {answer.ReplaceLineEndings(" ")}");
            output.WriteLine($"RIGHT: {higher} of {amounts.Count}");
            if (Environment.GetEnvironmentVariable("BRAINSPAWN_SHOTS") is { Length: > 0 } shots) await page.ScreenshotAsync(new() { Path = Path.Combine(shots, "code-table.png") });
            await Assertions.Expect(page.Locator(".step", new() { HasText = "Run code" }).First).ToBeVisibleAsync();
            await Assertions.Expect(page.Locator(".step", new() { HasText = "tables[" }).First).ToBeVisibleAsync(); // and has not copied ninety numbers
            Assert.Matches($@"\b{higher}\b", answer);
        }
        finally { try { Directory.Delete(folder, true); } catch (IOException) { } } // the model may still hold a file for a moment
    }
}
