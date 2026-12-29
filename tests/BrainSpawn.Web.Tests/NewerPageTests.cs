using System.Text.RegularExpressions;
using Microsoft.Playwright;

namespace BrainSpawn.Web.Tests;

/// <summary>A page can be open for days. It says when the website has a newer version, and loads it only when the user wants it.</summary>
public class NewerPageTests(Site site) : IClassFixture<Site>
{
    [Fact]
    public async Task An_open_page_offers_the_newer_version()
    {
        await using var app = await AppRig.OpenAsync(site);
        var page = app.Page;
        await page.Clock.InstallAsync();
        await app.ReloadAsync();
        await page.Locator("#composer").WaitForAsync();
        var asked = 0;
        var answer = "same";
        await page.RouteAsync("**/_framework/dotnet.js", async route =>
        {
            Interlocked.Increment(ref asked);
            if (answer == "none") { await route.AbortAsync(); return; }
            var real = await route.FetchAsync();
            await route.FulfillAsync(new() { Response = real, Body = answer == "same" ? await real.TextAsync() : Regex.Replace(await real.TextAsync(), @"BrainSpawn\.Web\.[a-z0-9]+\.wasm", "BrainSpawn.Web.newer12345.wasm") });
        });
        await LaterAsync();
        await Assertions.Expect(page.Locator("#newer")).ToHaveCountAsync(0); // nothing has changed

        answer = "none"; // without a connection it asks again later
        await LaterAsync();
        await Assertions.Expect(page.Locator("#newer")).ToHaveCountAsync(0);

        answer = "newer";
        await LaterAsync();
        await Assertions.Expect(page.Locator("#newer")).ToHaveTextAsync("Update BrainSpawn");
        await app.ShotAsync("newer-version");
        await page.EvaluateAsync("window.before = true");
        await page.UnrouteAsync("**/_framework/dotnet.js");
        await page.Locator("#newer").ClickAsync();
        await page.WaitForFunctionAsync("!window.before");
        await page.Locator("#composer").WaitForAsync(new() { Timeout = 60_000 });
        await Assertions.Expect(page.Locator("#newer")).ToHaveCountAsync(0);

        async Task LaterAsync()
        {
            var before = asked;
            await page.Clock.FastForwardAsync("31:00");
            for (var i = 0; i < 100 && asked == before; i++) await Task.Delay(100);
            Assert.Equal(before + 1, asked);
            await Task.Delay(500);
        }
    }
}
