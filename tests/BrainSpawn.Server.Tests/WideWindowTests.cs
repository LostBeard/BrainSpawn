using Microsoft.Playwright;
using Xunit.Abstractions;

namespace BrainSpawn.Server.Tests;

/// <summary>A large screen is used, and a small one still has everything one below the other.</summary>
public class WideWindowTests(ITestOutputHelper output)
{
    [WindowFact]
    public async Task Pages_stand_in_two_columns_where_there_is_room()
    {
        await using var app = await ToyWindow.OpenAsync(output, "train", 1920, 1000);
        var page = app.Page;
        foreach (var (width, height) in new[] { (1920, 1000), (1280, 800), (1000, 700), (390, 780) })
        {
            await page.SetViewportSizeAsync(width, height);
            foreach (var (path, left, right) in new[] { ("train", "#lesson", "#examples-look"), ("activity", "#loaded", "h2:text-is('Requests')"), ("device", "#run", ".steps") })
            {
                await page.EvaluateAsync($"location.hash = '#/{path}'");
                await Assertions.Expect(page.Locator(right)).ToBeVisibleAsync(new() { Timeout = 20_000 });
                var (a, b) = ((await page.Locator(left).BoundingBoxAsync())!, (await page.Locator(right).BoundingBoxAsync())!);
                if (width >= 1200) Assert.True(b.X >= a.X + a.Width, $"{path} at {width}: {right} is not beside {left}");
                else Assert.True(b.Y >= a.Y + a.Height, $"{path} at {width}: {right} is not below {left}");
                Assert.True(await page.EvaluateAsync<bool>("() => document.documentElement.scrollWidth <= innerWidth && document.querySelector('.page-body').scrollWidth <= document.querySelector('.page-body').clientWidth"), $"{path} at {width} is too wide");
            }
        }
        app.AssertClean();
    }

    [WindowFact]
    public async Task The_settings_of_a_chat_stand_beside_it_where_there_is_room()
    {
        await using var app = await ToyWindow.OpenAsync(output, "", 1920, 1000);
        var page = app.Page;
        await page.Locator("#model").SelectOptionAsync("tinystories:260k", new() { Timeout = 60_000 });
        await page.Locator("#composer").FillAsync("Tell me about a dog");
        await page.Keyboard.PressAsync("Enter");
        await Assertions.Expect(page.Locator(".message.assistant:not(.writing) .under")).ToHaveCountAsync(1, new() { Timeout = 120_000 });
        await page.Locator("#chat-settings-button").ClickAsync();
        var card = page.Locator("#chat-settings");
        await card.Locator("summary").First.ClickAsync();
        foreach (var (width, height, beside) in new[] { (1920, 1000, true), (1920, 500, true), (1400, 800, true), (1280, 800, false), (390, 780, false) })
        {
            await page.SetViewportSizeAsync(width, height);
            var (settings, box) = ((await card.BoundingBoxAsync())!, (await page.Locator("#composer").BoundingBoxAsync())!);
            if (beside)
            {
                Assert.True(settings.X >= box.X + box.Width, $"{width}: the settings cover the message box");
                var answer = (await page.Locator(".message.assistant").First.BoundingBoxAsync())!;
                Assert.True(settings.X >= answer.X + answer.Width, $"{width}: the settings cover the answer");
                Assert.True(settings.Y >= 0 && settings.Y + settings.Height <= height, $"{width} x {height}: the settings go beyond the window");
                Assert.True(box.Width >= 500, $"{width}: only {box.Width} for the message box");
            }
            else Assert.True(settings.Y + settings.Height <= box.Y, $"{width}: the settings are not above the message box");
            await app.ShotAsync($"chat-settings-{width}-{height}");
        }
        app.AssertClean();
    }
}
