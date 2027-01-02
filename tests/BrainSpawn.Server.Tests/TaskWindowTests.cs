using BrainSpawn.Brain;
using Microsoft.Playwright;

namespace BrainSpawn.Server.Tests;

/// <summary>Scheduled tasks as the user sees them: the real page on its real server, with a real model. Needs the web app in artifacts/web.</summary>
public sealed class TaskWindowTests
{
    [WindowTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task One_is_made_runs_and_is_gone_on_with(bool small)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "BrainSpawn.slnx"))) root = root.Parent!;
        var web = Path.Combine(root.FullName, "artifacts", "web", "wwwroot");
        Assert.True(File.Exists(Path.Combine(web, "index.html")), "No web app in artifacts/web. Run tools/build-desktop.sh");
        var folder = Path.Combine(Path.GetTempPath(), "brainspawn-test-" + Guid.NewGuid().ToString("N"));
        var data = new DataFolder(Path.Combine(folder, "data"));
        var (log, said) = (new List<string>(), new List<string>());
        void Write(string line) { lock (log) log.Add(line); }
        var models = new ModelsHost(data, Write, "cpu", () => []);
        await ModelUpdateTests.DownloadAsync(models.Brain);
        var assistants = new AssistantsHost(data.Path, Write);
        await assistants.Assistants.SaveAsync(new(new('b', 32), "Scout", "Looks things up.", new(), Tools: [WebPage.Name]));
        var tasks = HiveHost.TasksOf(data, models.Brain, Write, assistants, quiet: TimeSpan.Zero);
        var server = await AppServer.StartAsync(web, data, new ServerRig.Desktop(), brain: models.Brain, assistants: assistants, tasks: tasks);
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new() { Channel = "chromium" });
        Assertions.SetDefaultExpectTimeout(20_000);
        var page = await (await browser.NewContextAsync(new() { ColorScheme = small ? ColorScheme.Light : ColorScheme.Dark, ViewportSize = new() { Width = small ? 400 : 1280, Height = small ? 740 : 860 } })).NewPageAsync();
        page.PageError += (_, e) => { lock (said) said.Add($"page error: {e}"); };
        async Task ShotAsync(string name) { if (Environment.GetEnvironmentVariable("BRAINSPAWN_SHOTS") is { Length: > 0 } shots) await page.ScreenshotAsync(new() { Path = Path.Combine(shots, $"{name}-{(small ? "small" : "desktop")}.png"), FullPage = true }); }
        try
        {
            await page.GotoAsync(server.WindowAddress);
            await page.Locator(".shell").WaitForAsync(new() { Timeout = 60_000 });
            await page.EvaluateAsync("location.hash = '#/scheduled'");
            await Assertions.Expect(page.Locator("#no-tasks")).ToBeVisibleAsync();
            await page.Locator("#task-new").ClickAsync();
            await page.Locator("#task-name").FillAsync("Bedtime story");
            await page.Locator("#task-save").ClickAsync();
            await Assertions.Expect(page.Locator("#task-error")).ToHaveTextAsync("Write what should be asked.");
            await page.Locator("#task-ask").FillAsync("Tell me a story about example.org");
            await page.Locator("#task-time").FillAsync("06:30");
            await page.Locator("#task-when").SelectOptionAsync("days");
            await page.Locator("#task-days input[value=Friday]").UncheckAsync();
            await page.Locator("#task-who").SelectOptionAsync("a:" + new string('b', 32));
            await Assertions.Expect(page.Locator("#task-tools input")).ToHaveCountAsync(1); // the only one it has
            await page.Locator("#task-who").SelectOptionAsync("m:tinystories:260k");
            await page.Locator($"#task-tools input[value={WebPage.Name}]").CheckAsync();
            await ShotAsync("task-form");
            await page.Locator("#task-save").ClickAsync();

            var row = page.Locator("[data-task='Bedtime story']");
            await Assertions.Expect(row).ToContainTextAsync("Mon, Tue, Wed, Thu at 06:30");
            await Assertions.Expect(row.Locator("[data-next]")).ToHaveTextAsync(new System.Text.RegularExpressions.Regex(@"^Next: (Mon|Tue|Wed|Thu), \w{3} \d+, 06:30$"));
            var saved = Assert.Single(await tasks.Files.ListAsync());
            Assert.Equal(("Bedtime story", "tinystories:260k", true), (saved.Name, saved.Model, saved.On));
            Assert.Equal([WebPage.Name], saved.Allowed);
            await row.GetByRole(AriaRole.Switch).UncheckAsync();
            await Assertions.Expect(row.Locator("[data-next]")).ToHaveTextAsync("Switched off");
            await row.GetByRole(AriaRole.Switch).CheckAsync();

            // One that runs while the user is on another page is marked in the sidebar.
            await page.EvaluateAsync("location.hash = '#/settings'");
            await tasks.RunNowAsync(saved.Id);
            await Assertions.Expect(page.Locator("#more [data-new-results]")).ToContainTextAsync("1", new() { Timeout = 60_000 });
            await page.EvaluateAsync("location.hash = '#/scheduled'");
            await Assertions.Expect(row.Locator("[data-unread='1']")).ToBeVisibleAsync();
            await ShotAsync("tasks");
            await row.GetByRole(AriaRole.Link).ClickAsync();
            var result = page.Locator("#task-results [data-result=answer]");
            await Assertions.Expect(result).ToHaveCountAsync(1);
            await Assertions.Expect(page.Locator("[data-new-results]")).ToHaveCountAsync(0); // it was seen
            await ShotAsync("task-result");
            Assert.True(await page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= innerWidth"));

            await page.Locator("#task-run").ClickAsync();
            await Assertions.Expect(result).ToHaveCountAsync(2, new() { Timeout = 60_000 });
            var told = (await result.First.Locator(".prose").InnerTextAsync()).Trim();
            await result.First.Locator("[data-go-on]").ClickAsync();
            await Assertions.Expect(page.Locator(".message.user .bubble")).ToHaveTextAsync("Tell me a story about example.org");
            Assert.Equal(told, (await page.Locator(".message.assistant .prose").InnerTextAsync()).Trim());
            await ShotAsync("task-chat");

            await page.EvaluateAsync($"location.hash = '#/scheduled/{saved.Id}'");
            await page.Locator("#task-delete").ClickAsync();
            await page.Locator("#task-delete-agree").ClickAsync();
            await Assertions.Expect(page.Locator("#no-tasks")).ToBeVisibleAsync();
            Assert.Empty(await tasks.Files.ListAsync());
            lock (said) Assert.Empty(said);
        }
        catch { await ShotAsync("task-failed"); lock (said) foreach (var line in said) Console.WriteLine(line); throw; }
        finally
        {
            await server.DisposeAsync();
            await tasks.DisposeAsync();
            await assistants.DisposeAsync();
            await models.DisposeAsync();
            Directory.Delete(folder, recursive: true);
        }
    }
}
