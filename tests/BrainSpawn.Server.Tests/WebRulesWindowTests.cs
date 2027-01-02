using BrainSpawn.Brain;
using Microsoft.Playwright;
using Xunit.Abstractions;

namespace BrainSpawn.Server.Tests;

/// <summary>The user limits which websites are opened: the real page on its real server. Nothing reaches the internet, as what is opened is refused before.</summary>
public sealed class WebRulesWindowTests(ITestOutputHelper output)
{
    [WindowTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Websites_are_listed_and_the_reader_keeps_to_it(bool small)
    {
        var folder = Directory.CreateTempSubdirectory("brainspawn-rules-").FullName;
        void Log(string line) { try { output.WriteLine(line); } catch (InvalidOperationException) { } } // the test is over
        try
        {
            await using var people = new AssistantsHost(folder, Log);
            await using var server = await AppServer.StartAsync(WindowFactAttribute.Web, new DataFolder(folder), new ServerRig.Desktop(), assistants: people);
            using var playwright = await Playwright.CreateAsync();
            await using var browser = await playwright.Chromium.LaunchAsync(new() { Channel = "chromium" });
            var page = await (await browser.NewContextAsync(new() { ColorScheme = small ? ColorScheme.Light : ColorScheme.Dark, ViewportSize = new() { Width = small ? 400 : 1280, Height = small ? 740 : 860 } })).NewPageAsync();
            async Task ShotAsync(string name) { if (Environment.GetEnvironmentVariable("BRAINSPAWN_SHOTS") is { Length: > 0 } shots) await page.ScreenshotAsync(new() { Path = Path.Combine(shots, $"{name}-{(small ? "small" : "desktop")}.png") }); }
            await page.GotoAsync(server.WindowAddress);
            await page.Locator(".shell").WaitForAsync(new() { Timeout = 60_000 });
            await page.EvaluateAsync("location.hash = '#/tools'");
            var (card, reach, sites, save) = (page.Locator("#web-rules[data-looked=yes]"), page.Locator("#rules-reach"), page.Locator("#rules-sites"), page.Locator("#rules-save"));
            await Assertions.Expect(card).ToBeVisibleAsync(new() { Timeout = 20_000 });
            await Assertions.Expect(reach).ToHaveValueAsync("All");
            await Assertions.Expect(sites).ToHaveCountAsync(0);

            await reach.SelectOptionAsync("Only");
            await save.ClickAsync();
            await Assertions.Expect(page.Locator("#rules-problem")).ToHaveTextAsync("Add at least one website.");
            await sites.FillAsync("https://www.example.com/news\nexample");
            await save.ClickAsync();
            await Assertions.Expect(page.Locator("#rules-problem")).ToContainTextAsync("\"example\" isn't the name of a website");
            Assert.Equal(WebReach.All, (await people.Rules.RulesAsync()).Reach); // nothing of it is kept
            await sites.FillAsync("https://www.example.com/news\nexample.org");
            await save.ClickAsync();
            await Assertions.Expect(page.Locator("#rules-done")).ToHaveTextAsync("Saved.");
            await Assertions.Expect(sites).ToHaveValueAsync("example.com\nexample.org");
            await card.ScrollIntoViewIfNeededAsync();
            await ShotAsync("web-rules");
            Assert.True(await page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= innerWidth"));
            Assert.Contains("don't allow opening other.test", (await people.Pages.ReadAsync("https://other.test/", "", default)).Text);

            await page.ReloadAsync();
            await Assertions.Expect(card).ToBeVisibleAsync(new() { Timeout = 60_000 });
            await Assertions.Expect(reach).ToHaveValueAsync("Only");
            await Assertions.Expect(sites).ToHaveValueAsync("example.com\nexample.org");
            await reach.SelectOptionAsync("All");
            await save.ClickAsync();
            await Assertions.Expect(page.Locator("#rules-done")).ToBeVisibleAsync();
            Assert.Equal(WebReach.All, (await people.Rules.RulesAsync()).Reach);
        }
        finally { Directory.Delete(folder, recursive: true); }
    }
}
