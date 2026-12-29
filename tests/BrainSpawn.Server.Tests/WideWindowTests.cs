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
            if (width == 1920)
            {
                await page.EvaluateAsync("location.hash = '#/device'");
                await page.Locator("#run").ClickAsync();
                await Assertions.Expect(page.Locator("#verdict")).ToBeVisibleAsync(new() { Timeout = 90_000 });
                var tops = await page.Locator("#verdict > .card").EvaluateAllAsync<double[]>("all => all.slice(0, 2).map(e => e.getBoundingClientRect().top)");
                Assert.Equal(tops[0], tops[1]);
            }
            foreach (var (path, left, right) in new[] { ("train", "#lesson", "#examples-look"), ("activity", "#loaded", "h2:text-is('Requests')"), ("device", ".steps", "#verdict") })
            {
                await page.EvaluateAsync($"location.hash = '#/{path}'");
                await Assertions.Expect(page.Locator(right)).ToBeVisibleAsync(new() { Timeout = 20_000 });
                var (a, b) = ((await page.Locator(left).BoundingBoxAsync())!, (await page.Locator(right).BoundingBoxAsync())!);
                if (width >= 1200) Assert.True(b.X >= a.X + a.Width, $"{path} at {width}: {right} is not beside {left}");
                else if (path == "device") Assert.True(a.Y >= b.Y + b.Height, $"at {width} the steps come before what came of them");
                else Assert.True(b.Y >= a.Y + a.Height, $"{path} at {width}: {right} is not below {left}");
                Assert.True(await page.EvaluateAsync<bool>("() => document.documentElement.scrollWidth <= innerWidth && document.querySelector('.page-body').scrollWidth <= document.querySelector('.page-body').clientWidth"), $"{path} at {width} is too wide");
            }
        }
        app.AssertClean();
    }

    /// <summary>TJ, 2026-12-28, about Unsloth's Model Hub: it says at the top what the computer has.</summary>
    [WindowFact]
    public async Task The_models_page_says_what_the_computer_has()
    {
        await using var app = await ToyWindow.OpenAsync(output, "models", 1680, 1050);
        var (page, computer) = (app.Page, app.Page.Locator("#computer"));
        await Assertions.Expect(computer).ToContainTextAsync("in 1 model", new() { Timeout = 60_000 });
        var state = await app.Brain.StateAsync();
        await Assertions.Expect(computer).ToContainTextAsync(BrainSpawn.Brain.ModelInfo.InWords(state.Ram) + " memory");
        await Assertions.Expect(computer).ToContainTextAsync("free on the disk");
        await Assertions.Expect(computer.GetByText("graphics memory for models")).ToHaveCountAsync(state.Device == BrainSpawn.Brain.BrainState.Processor ? 0 : 1);
        await app.ShotAsync("models-computer-1680");
        await page.SetViewportSizeAsync(390, 780);
        Assert.Equal(0, await page.EvaluateAsync<int>("Math.max(...[document.documentElement, document.querySelector('main')].map(e => e.scrollWidth - e.clientWidth))"));
        await Task.Delay(500); // the sidebar slides away
        await app.ShotAsync("models-computer-390");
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
        async Task<double> LeftAsync(string what) => await page.Locator(what).First.EvaluateAsync<double>("e => e.getBoundingClientRect().left");
        await page.Locator(".message.assistant .prose").EvaluateAsync("e => { e.style.minHeight = '2000px'; }"); // long enough to roll
        foreach (var (width, height, beside) in new[] { (1920, 1000, true), (1920, 500, true), (1400, 800, true), (1280, 800, false), (390, 780, false) })
        {
            await page.SetViewportSizeAsync(width, height);
            var (words, below) = (await LeftAsync(".message.assistant"), await LeftAsync(".dock form"));
            Assert.True(Math.Abs(words - below) <= 1, $"{width}: the answer begins at {words}, the message box at {below}");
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
