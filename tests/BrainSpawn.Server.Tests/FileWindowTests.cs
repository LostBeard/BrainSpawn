using System.Text.RegularExpressions;
using BrainSpawn.Brain;
using Microsoft.Playwright;
using Xunit.Abstractions;

namespace BrainSpawn.Server.Tests;

/// <summary>A long file is searched by meaning, too: the app's real page on its real server, with a real chat model and the real one that compares. Needs the web app in artifacts/web.</summary>
public sealed class FileWindowTests(ITestOutputHelper output)
{
    const string Question = "How does the app update itself?"; // the plan says it in other words

    [ModelsFact]
    public async Task A_passage_in_other_words_is_found_when_the_user_wants_that()
    {
        var folder = Path.Combine(Path.GetTempPath(), "brainspawn-test-" + Guid.NewGuid().ToString("N"));
        var (data, said) = (new DataFolder(folder), new List<string>());
        var models = new ModelsHost(data, _ => { }, Environment.GetEnvironmentVariable("BRAINSPAWN_DEVICE"), () => []);
        Directory.CreateDirectory(models.Brain.Folder);
        void Put(string files) { foreach (var file in Directory.GetFiles(ModelsFactAttribute.Folder!, files)) File.Copy(file, Path.Combine(models.Brain.Folder, Path.GetFileName(file))); }
        Put("*smollm2-360m*");
        var server = await AppServer.StartAsync(WindowFactAttribute.Web, data, new ServerRig.Desktop(), brain: models.Brain);
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new() { Channel = "chromium" });
        Assertions.SetDefaultExpectTimeout(20_000);
        var page = await (await browser.NewContextAsync(new() { ColorScheme = ColorScheme.Dark, ViewportSize = new() { Width = 1280, Height = 860 } })).NewPageAsync();
        page.Console += (_, m) => { lock (said) said.Add($"{m.Type}: {m.Text}"); };
        page.PageError += (_, e) => { lock (said) said.Add($"page error: {e}"); };
        async Task ShotAsync(string name) { if (Environment.GetEnvironmentVariable("BRAINSPAWN_SHOTS") is { Length: > 0 } shots) await page.ScreenshotAsync(new() { Path = Path.Combine(shots, name + ".png") }); }
        // In a new chat with the plan. What the model got of it stands below the question.
        async Task<string> ReadForAsync(string name)
        {
            await page.EvaluateAsync("location.hash = '#/'");
            await page.GetByRole(AriaRole.Link, new() { Name = "New chat" }).First.ClickAsync();
            await page.Locator("#model").SelectOptionAsync(new SelectOptionValue { Label = "SmolLM2 360M" }, new() { Timeout = 60_000 });
            await page.Locator("#add-files").SetInputFilesAsync(new FilePayload { Name = "plan.md", MimeType = "text/markdown", Buffer = await File.ReadAllBytesAsync(TextFileTests.Plan) });
            await Assertions.Expect(page.Locator("#files")).ToContainTextAsync("plan.md");
            await page.Locator("#composer").FillAsync(Question);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            await page.Locator("#composer").PressAsync("Enter");
            var read = page.Locator("details", new() { HasTextRegex = new Regex(@"^\s*Read .* of plan\.md") });
            await Assertions.Expect(read).ToHaveCountAsync(1, new() { Timeout = 120_000 });
            output.WriteLine($"{name}: looked up after {clock.ElapsedMilliseconds} ms");
            await read.Locator("summary").ClickAsync();
            await Assertions.Expect(page.Locator("#again")).ToBeVisibleAsync(new() { Timeout = 240_000 });
            await ShotAsync("files-" + name);
            output.WriteLine($"{name}: {await page.Locator(".message.assistant").Last.InnerTextAsync()}");
            return await read.TextContentAsync() ?? "";
        }
        try
        {
            await page.GotoAsync(server.WindowAddress);
            await page.Locator(".shell").WaitForAsync(new() { Timeout = 60_000 });
            output.WriteLine($"By words: {((await ReadForAsync("words")).Contains("Velopack") ? "found" : "not found")}");

            await page.EvaluateAsync("location.hash = '#/settings'");
            var search = page.GetByRole(AriaRole.Switch, new() { Name = "Search long files by meaning" });
            await Assertions.Expect(search).Not.ToBeCheckedAsync(); // only when the user wants it
            await search.CheckAsync();
            await Assertions.Expect(page.Locator("#file-finder-needs")).ToBeVisibleAsync();
            await Assertions.Expect(page.Locator("#file-finder [data-model='all-minilm']")).ToContainTextAsync("Download");
            await page.Locator("#file-finder").ScrollIntoViewIfNeededAsync();
            await ShotAsync("files-setting-needs");
            Put("*MiniLM*");
            await page.ReloadAsync();
            await Assertions.Expect(search).ToBeCheckedAsync(new() { Timeout = 60_000 });
            await Assertions.Expect(page.Locator("#file-finder-needs")).ToHaveCountAsync(0);

            Assert.Contains("Velopack", await ReadForAsync("meaning"));
            await page.EvaluateAsync("location.hash = '#/settings'");
            await Assertions.Expect(page.Locator("#file-finder")).ToHaveAttributeAsync("data-last", new Regex(@"^\d+ in \d+ ms$"));
            output.WriteLine($"Compared {await page.Locator("#file-finder").GetAttributeAsync("data-last")}");
            await Assertions.Expect(page.Locator("#file-finder-problem")).ToHaveCountAsync(0);

            // After a start of the app nothing is compared a second time.
            await page.ReloadAsync();
            await page.Locator(".chats a").First.ClickAsync(new() { Timeout = 60_000 });
            await page.Locator("#composer").FillAsync(Question);
            await page.Locator("#composer").PressAsync("Enter");
            await Assertions.Expect(page.Locator(".message.assistant:not(.writing) .under")).ToHaveCountAsync(2, new() { Timeout = 240_000 }); // below a finished answer
            await ShotAsync("files-again");
            await page.EvaluateAsync("location.hash = '#/settings'");
            await Assertions.Expect(page.Locator("#file-finder")).ToHaveAttributeAsync("data-last", new Regex(@"^0 in \d+ ms$"));
            lock (said) Assert.DoesNotContain(said, s => s.StartsWith("page error") || s.Contains("by words alone"));
        }
        catch { await ShotAsync("files-failed"); lock (said) output.WriteLine(string.Join('\n', said.TakeLast(20))); throw; }
        finally
        {
            await server.DisposeAsync();
            await models.DisposeAsync();
            Directory.Delete(folder, recursive: true);
        }
    }
}
