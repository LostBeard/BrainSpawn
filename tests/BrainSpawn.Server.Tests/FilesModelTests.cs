using System.Text.RegularExpressions;
using BrainSpawn.Brain;
using BrainSpawn.Server;
using Microsoft.Playwright;
using Xunit.Abstractions;

namespace BrainSpawn.Server.Tests;

/// <summary>A small model answers from a file that is many times as long as what it can read.</summary>
public class FilesModelTests(ITestOutputHelper output)
{
    static readonly (string Asked, string Right)[] Questions =
    [
        ("Which licence does the video model LTX-Video have?", "(?i)open weights"),
        ("How many characters of notes is an assistant told at most?", "2[,. ]?400"),
        ("How many tokens can a model read in a browser?", "4[,. ]?096"),
        ("Is anybody allowed to read the source code of Unsloth for this project?", @"(?i)\bno\b|\bnot\b|never|only"),
        ("Which sentence does somebody read aloud to agree to the use of their voice?", "(?i)my own voice"),
        ("What is an update tested with before a release?", "(?i)github"),
    ];

    [ModelsFact]
    public async Task A_small_model_answers_from_a_long_file()
    {
        var folder = Directory.CreateTempSubdirectory("brainspawn-files-").FullName;
        try
        {
            void Log(string line) { try { output.WriteLine(line); } catch (InvalidOperationException) { } } // the test is over
            await using var brain = new NativeBrain(ModelsFactAttribute.Folder!, Log, Environment.GetEnvironmentVariable("BRAINSPAWN_DEVICE")) { LongestChat = 4096 };
            await using var server = await AppServer.StartAsync(WindowFactAttribute.Web!, new DataFolder(folder), new ServerRig.Desktop(), brain: brain);
            using var playwright = await Playwright.CreateAsync();
            await using var browser = await playwright.Chromium.LaunchAsync(new() { Channel = "chromium" });
            var page = await (await browser.NewContextAsync(new() { ColorScheme = ColorScheme.Light, ViewportSize = new() { Width = 1280, Height = 860 } })).NewPageAsync();
            await page.GotoAsync(server.WindowAddress);
            await page.Locator(".shell").WaitForAsync(new() { Timeout = 60_000 });
            await page.Locator("#model").SelectOptionAsync("qwen3:0.6b-q8_0");
            // Always the likeliest word: with the default of 0.7 it was luck whether enough answers were right.
            await page.Locator("#chat-settings-button").ClickAsync();
            await page.Locator("#temperature").FillAsync("0");
            await page.Locator("#chat-settings-button").ClickAsync();

            var (with, without) = (0, 0);
            foreach (var (asked, right) in Questions)
            {
                if (await AskAsync(asked, right, file: true)) with++;
                if (asked == Questions[0].Asked && Environment.GetEnvironmentVariable("BRAINSPAWN_SHOTS") is { Length: > 0 } shots) await page.ScreenshotAsync(new() { Path = Path.Combine(Directory.CreateDirectory(shots).FullName, "files-model.png") });
                if (await AskAsync(asked, right, file: false)) without++;
            }
            output.WriteLine($"RIGHT: {with} of {Questions.Length} with the file, {without} without it");
            Assert.True(with >= 4 && with > without, $"{with} of {Questions.Length} right with the file, {without} without it.");

            async Task<bool> AskAsync(string question, string right, bool file)
            {
                await page.GetByRole(AriaRole.Link, new() { Name = "New chat" }).Or(page.GetByRole(AriaRole.Button, new() { Name = "New chat" })).First.ClickAsync();
                await Assertions.Expect(page.Locator(".message")).ToHaveCountAsync(0);
                if (file) await page.Locator("#add-files").SetInputFilesAsync(TextFileTests.Plan);
                if (file) await Assertions.Expect(page.Locator("#files .file:not(#reading-file)")).ToHaveCountAsync(1);
                var clock = System.Diagnostics.Stopwatch.StartNew();
                await page.Locator("#composer").FillAsync(question);
                await page.Keyboard.PressAsync("Enter");
                await Assertions.Expect(page.Locator(".message.assistant:not(.writing) .under")).ToHaveCountAsync(1, new() { Timeout = 300_000 });
                await Assertions.Expect(page.Locator("#send")).ToHaveCountAsync(1, new() { Timeout = 300_000 });
                var answer = (await page.Locator(".message.assistant .prose").Last.InnerTextAsync()).Trim();
                var good = Regex.IsMatch(answer, right);
                output.WriteLine($"{(good ? "right" : "WRONG")} {(file ? "with" : "without")} the file, {clock.Elapsed.TotalSeconds:0} s: {question} => {answer.ReplaceLineEndings(" ")}");
                if (file) output.WriteLine("   " + await page.Locator(".from-file summary").InnerTextAsync());
                return good;
            }
        }
        finally { Directory.Delete(folder, recursive: true); }
    }
}
