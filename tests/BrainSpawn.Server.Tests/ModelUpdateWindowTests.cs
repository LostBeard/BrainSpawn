using Microsoft.Playwright;
using Xunit.Abstractions;

namespace BrainSpawn.Server.Tests;

/// <summary>TJ, 2026-12-28: tell the user when a downloaded model has a newer version. In the app's window, with the real 1 MB model.</summary>
public sealed class ModelUpdateWindowTests(ITestOutputHelper output)
{
    static readonly LocatorAssertionsToHaveCountOptions Slow = new() { Timeout = 60_000 };

    [WindowTheory]
    [InlineData(true, 1280, 860)]
    [InlineData(true, 390, 780)]
    [InlineData(false, 1280, 860)]
    public async Task The_page_says_so_and_gets_it_when_the_user_wants_it(bool recorded, int width, int height)
    {
        await using var app = await ToyWindow.OpenAsync(output, "settings", width, height);
        var page = app.Page;
        ModelUpdateTests.MakeOlder(app.Brain, recorded);
        await page.EvaluateAsync("location.hash = '#/models'");
        var row = page.Locator($"[data-model='{ModelUpdateTests.Toy}']").First;
        var note = row.Locator("[data-update]");
        await Assertions.Expect(row).ToHaveAttributeAsync("data-here", "yes", new() { Timeout = 60_000 });
        if (!recorded)
        {
            await row.Locator("[data-settings]").ClickAsync();
            var check = page.Locator("[data-check-version]");
            await Assertions.Expect(check).ToHaveCountAsync(1, Slow);
            await Assertions.Expect(note).ToHaveCountAsync(0); // no sign for what nobody knows
            await app.ShotAsync("model-update-unknown");
            await check.ClickAsync();
            await Assertions.Expect(check).ToHaveCountAsync(0, Slow);
            await Assertions.Expect(page.Locator("[data-version-found]")).ToHaveTextAsync("There is a newer version of this model.");
        }
        await Assertions.Expect(note).ToHaveCountAsync(1, Slow);
        await Assertions.Expect(note).ToContainTextAsync("A newer version");
        await Assertions.Expect(note).ToContainTextAsync("This one keeps working.");
        await note.ScrollIntoViewIfNeededAsync();
        await app.ShotAsync($"model-update-{(recorded ? "known" : "read")}-{width}");
        Assert.Equal(0, await page.EvaluateAsync<int>("Math.max(...[document.documentElement, document.querySelector('main')].map(e => e.scrollWidth - e.clientWidth))"));
        await row.GetByRole(AriaRole.Button, new() { NameRegex = new("^Delete ") }).ClickAsync(); // as the note says
        await Assertions.Expect(row).ToHaveAttributeAsync("data-here", "no", new() { Timeout = 60_000 });
        await Assertions.Expect(note).ToHaveCountAsync(0);
        await row.GetByRole(AriaRole.Button, new() { Name = "Download" }).ClickAsync();
        await Assertions.Expect(row).ToHaveAttributeAsync("data-here", "yes", new() { Timeout = 60_000 });
        await Assertions.Expect(note).ToHaveCountAsync(0);
        Assert.False(Assert.Single(await app.Brain.UpdatesAsync(default)).Newer);
        app.AssertClean();
    }
}
