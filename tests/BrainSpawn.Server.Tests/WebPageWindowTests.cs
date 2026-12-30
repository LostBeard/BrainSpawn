using System.Text.Json;
using System.Text.RegularExpressions;
using BrainSpawn.Brain;
using Microsoft.Playwright;
using Xunit.Abstractions;

namespace BrainSpawn.Server.Tests;

/// <summary>An assistant of the desktop app reads a page of the web, with a real model. The website is one of ours.</summary>
public class WebPageWindowTests(ITestOutputHelper output)
{
    [ModelsFact]
    public async Task It_asks_first_and_shows_what_it_read()
    {
        Assert.True(File.Exists(Path.Combine(WindowFactAttribute.Web, "index.html")), "No web app in artifacts/web. Run tools/build-desktop.sh");
        var folder = Directory.CreateTempSubdirectory("brainspawn-page-").FullName;
        try
        {
            void Log(string line) { try { output.WriteLine(line); } catch (InvalidOperationException) { } } // the test is over
            Directory.CreateDirectory(Path.Combine(folder, "assistants"));
            await File.WriteAllTextAsync(Path.Combine(folder, "assistants", new string('a', 32) + ".json"), JsonSerializer.Serialize(new { id = new string('a', 32), name = "Ann", about = "", model = "qwen3:0.6b-q8_0",
                choices = new { instructions = "Use your tools. Answer in one sentence.", temperature = 0 }, tools = new[] { WebPage.Name }, permission = "AskWhenRisky" }));
            var pages = new FerryPages();
            await using var brain = new NativeBrain(ModelsFactAttribute.Folder!, Log);
            await using var people = new AssistantsHost(folder, Log) { Pages = pages };
            await using var server = await AppServer.StartAsync(WindowFactAttribute.Web, new DataFolder(folder), new ServerRig.Desktop(), brain: brain, assistants: people);
            using var playwright = await Playwright.CreateAsync();
            await using var browser = await playwright.Chromium.LaunchAsync(new() { Channel = "chromium" });
            var page = await (await browser.NewContextAsync(new() { ColorScheme = ColorScheme.Dark, ViewportSize = new() { Width = 1280, Height = 860 } })).NewPageAsync();
            await page.GotoAsync(server.WindowAddress);
            await page.Locator(".shell").WaitForAsync(new() { Timeout = 60_000 });
            await page.EvaluateAsync($"location.hash = '#/assistants/{new string('a', 32)}'");
            await Assertions.Expect(page.Locator($"#assistant-tools input[value={WebPage.Name}]")).ToBeCheckedAsync(new() { Timeout = 20_000 });
            await page.EvaluateAsync("location.hash = '#/assistants'");
            await page.GetByRole(AriaRole.Button, new() { Name = "Chat with Ann" }).ClickAsync();
            await page.Locator("#composer").FillAsync("When does the ferry leave? Look at https://ferries.example.com/times");
            await page.Locator("#composer").PressAsync("Enter");
            await Assertions.Expect(page.Locator("#allow-always")).ToHaveTextAsync("Allow this website in this chat", new() { Timeout = 240_000 });
            await Assertions.Expect(page.Locator("#may-it .arguments")).ToContainTextAsync("https://ferries.example.com/times");
            lock (pages.Asked) Assert.Empty(pages.Asked);
            await ShotAsync("desktop-page-asks");
            await page.Locator("#allow-always").ClickAsync();
            await Assertions.Expect(page.Locator("#again")).ToBeVisibleAsync(new() { Timeout = 240_000 });
            await Assertions.Expect(page.Locator(".step summary").First).ToHaveTextAsync(new Regex("^Used Web reader: https://ferries.example.com/times"));
            await Assertions.Expect(page.Locator(".sources a").First).ToHaveTextAsync("Ferries");
            await Assertions.Expect(page.Locator(".message.assistant > .prose")).ToContainTextAsync("7:45");
            await ShotAsync("desktop-page-read");

            async Task ShotAsync(string name)
            {
                if (Environment.GetEnvironmentVariable("BRAINSPAWN_SHOTS") is { Length: > 0 } shots) await page.ScreenshotAsync(new() { Path = Path.Combine(shots, name + ".png") });
            }
        }
        finally { try { Directory.Delete(folder, true); } catch (IOException) { } } // the model may still hold a file for a moment
    }
}

/// <summary>The web, as far as these tests go: it is always the same page.</summary>
sealed class FerryPages : IWebPages
{
    public List<string> Asked { get; } = [];
    public Task<ToolResult> ReadAsync(string address, string lookingFor, CancellationToken stop)
    {
        lock (Asked) Asked.Add(address);
        return Task.FromResult(new ToolResult($"The page {address}, \"Ferries\".\n\nThe ferry to the island leaves at 7:45 from pier four.", Sources: [new("Ferries", "https://ferries.example.com/times")]));
    }
}
