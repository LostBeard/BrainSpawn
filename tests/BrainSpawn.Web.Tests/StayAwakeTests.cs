using Microsoft.Playwright;

namespace BrainSpawn.Web.Tests;

/// <summary>A phone that turns its screen off stops the page, and a download with it. So the page keeps the screen on, but only as long as it has something to do.</summary>
public sealed class StayAwakeTests(Site site) : IClassFixture<Site>
{
    /// <summary>The browser's own lock; this only remembers what it gave.</summary>
    const string Remember = "window.locks = []; const ask = WakeLock.prototype.request; WakeLock.prototype.request = async function (type) { const lock = await ask.call(this, type); window.locks.push(lock); return lock; };";

    [Fact]
    public async Task The_screen_stays_on_while_a_model_is_downloaded_and_no_longer()
    {
        await using var app = await AppRig.OpenAsync(site, "models");
        await app.Context.GrantPermissionsAsync(["screen-wake-lock"]); // a browser without a window refuses it otherwise
        await app.Context.AddInitScriptAsync(Remember);
        await app.ReloadAsync();
        var page = app.Page;
        async Task HeldAsync(int held, int given)
        {
            var was = "";
            for (var i = 0; i < 60; i++, await Task.Delay(250))
                if ((was = await page.EvaluateAsync<string>("window.locks.filter(l => !l.released).length + ' of ' + window.locks.length")) == $"{held} of {given}") return;
            Assert.Fail($"{was} locks are held, and not {held} of {given}.");
        }
        var row = page.Locator("[data-model='qwen3:0.6b-q8_0']").First;
        await Assertions.Expect(row).ToBeVisibleAsync();
        await Task.Delay(3000);
        await HeldAsync(0, 0); // nothing to do, and the screen may go off
        await row.GetByRole(AriaRole.Button, new() { Name = "Download" }).ClickAsync();
        await HeldAsync(1, 1);
        await row.GetByRole(AriaRole.Button, new() { Name = "Stop" }).ClickAsync();
        await HeldAsync(0, 1);
        app.AssertClean();
    }
}
