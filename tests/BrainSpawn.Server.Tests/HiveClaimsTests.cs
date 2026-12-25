using BrainSpawn.TestTools;
using Microsoft.Playwright;

namespace BrainSpawn.Server.Tests;

public sealed partial class HiveTests
{
    /// <summary>What the user sees when two devices have taken the first place, on one of them.</summary>
    [WindowFact]
    public async Task The_page_asks_which_device_has_the_first_place()
    {
        await using var hub = await LocalHub.StartAsync();
        await using var pc = new Device("The PC", hub);
        await using var laptop = new Device("The laptop", hub);
        await using var mini = new Device("The mini", hub);
        foreach (var device in new[] { laptop, mini })
        {
            await LetInAsync(pc, device);
            await pc.Hive.MakeOwnerAsync(pc.Sees(device)!.Id);
        }
        foreach (var device in new[] { laptop, mini }) await device.UntilAsync(s => s.Devices.Count(d => d.Owner) == 3, "three owners");
        foreach (var device in new[] { pc, laptop, mini }) await device.StopAsync();
        foreach (var device in new[] { laptop, mini })
        {
            device.Start();
            await device.UntilAsync(s => s.In, "its hive");
            await device.Hive.RemoveAsync(device.Sees(pc)!.Id);
            if (device == laptop) await laptop.StopAsync();
        }
        laptop.Start();
        await using var server = await AppServer.StartAsync(WindowFactAttribute.Web, laptop.Data, new ServerRig.Desktop(), brain: laptop.Models.Brain, hive: laptop.Hive, assistants: laptop.People);
        foreach (var device in new[] { laptop, mini }) await device.UntilAsync(s => s.Claims is not null, "a question for the user");

        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new() { Channel = "chromium" });
        var page = await (await browser.NewContextAsync(new() { ColorScheme = ColorScheme.Dark, ViewportSize = new() { Width = 1280, Height = 860 } })).NewPageAsync();
        await page.GotoAsync(server.WindowAddress);
        await page.Locator(".shell").WaitForAsync(new() { Timeout = 60_000 });
        await page.EvaluateAsync("location.hash = '#/hive'");
        ILocatorAssertions Expect(string what) => Assertions.Expect(page.Locator(what));
        var claims = laptop.Hive.State.Claims!;
        await Expect("[data-claim='The laptop']").ToContainTextAsync(claims.Single(c => c.Me).Code);
        await Expect("[data-claim='The laptop'] .tag").ToHaveTextAsync("This device");
        await Expect("[data-claim='The mini']").ToContainTextAsync(claims.Single(c => !c.Me).Code);
        await Expect("[data-claim='The mini'] .tag").ToHaveCountAsync(0);
        await Expect("#invite").ToHaveCountAsync(0); // nothing can be changed until then
        await Expect("[aria-label='Remove The mini from the hive']").ToHaveCountAsync(0);
        await ShotAsync("hive-claims");
        await page.EmulateMediaAsync(new() { ColorScheme = ColorScheme.Light });
        await page.SetViewportSizeAsync(360, 740);
        await page.WaitForTimeoutAsync(400);
        Assert.True(await page.EvaluateAsync<int>("Math.max(...[document.documentElement, document.querySelector('main')].map(e => e.scrollWidth - e.clientWidth))") <= 0, "too wide");
        await ShotAsync("hive-claims-narrow");

        await page.Locator("[aria-label='Choose The mini']").ClickAsync();
        await Task.Delay(1000); // the list of before is back, with the PC on it, and the laptop removes it again: that must not hide the answer to what the user has just done
        await Expect("#hive-said").ToHaveTextAsync("The mini has the first place in the hive now. What was changed here before was done again: The PC was removed.");
        await Expect("#claims").ToHaveCountAsync(0);
        await mini.Hive.SettleAsync(claims.Single(c => !c.Me).Id);
        await Assertions.Expect(page.Locator("#devices [data-device='The mini']")).ToHaveAttributeAsync("data-here", "yes", new() { Timeout = 40_000 });
        await Expect("#invite").ToHaveCountAsync(1);
        Assert.Equal(["The laptop", "The mini"], laptop.Hive.State.Devices.Select(d => d.Name).Order(StringComparer.Ordinal));

        async Task ShotAsync(string name)
        {
            if (Environment.GetEnvironmentVariable("BRAINSPAWN_SHOTS") is { Length: > 0 } shots) await page.ScreenshotAsync(new() { Path = Path.Combine(Directory.CreateDirectory(shots).FullName, name + ".png") });
        }
    }
}
