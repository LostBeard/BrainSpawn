using BrainSpawn.Brain;
using Microsoft.Playwright;
using Xunit.Abstractions;

namespace BrainSpawn.Server.Tests;

/// <summary>The settings of one model, on the Models page of the app's window.</summary>
public sealed class ChoicesWindowTests(ITestOutputHelper output)
{
    const string Toy = "tinystories:260k";
    const string Large = "hf.co/unsloth/Qwen4-35B-A3B-GGUF:UD-Q4_K_XL";

    /// <summary>With the app's server and a real model of 1 MB.</summary>
    [WindowFact]
    public async Task What_is_chosen_on_the_Models_page_is_what_the_model_runs_with()
    {
        await using var app = await ToyWindow.OpenAsync(output, "models");
        var page = app.Page;
        var row = page.Locator($"#models [data-model='{Toy}']");
        await row.Locator("[data-settings]").ClickAsync(new() { Timeout = 60_000 });
        var choices = page.Locator($"[data-choices='{Toy}']");
        var said = choices.GetByRole(AriaRole.Status);
        await Assertions.Expect(said).ToHaveTextAsync("Changes count from the next answer.");
        await Assertions.Expect(choices.Locator("[data-choice=experts]")).ToHaveCountAsync(0); // it has none
        await Assertions.Expect(choices.Locator("[data-choice=reset]")).ToHaveCountAsync(0);
        Assert.Equal(["As in Settings", "2,048 tokens"], await choices.Locator("[data-choice=chat] option").AllInnerTextsAsync());

        await choices.Locator("[data-choice=chat]").SelectOptionAsync("2048");
        await choices.Locator("[data-choice=kv]").SelectOptionAsync("32");
        await choices.Locator("[data-choice=drafts]").SelectOptionAsync("2");
        await Assertions.Expect(choices.Locator("[data-choice=reset]")).ToBeVisibleAsync();
        await UntilAsync(() => app.Chosen(Toy) == new ModelChoice(2048, 32, 0, false));

        await row.GetByRole(AriaRole.Button, new() { Name = "Use", Exact = true }).ClickAsync();
        await page.EvaluateAsync("location.hash = '#/'");
        await page.Locator("#composer").FillAsync("Tell me about a dog");
        await page.Keyboard.PressAsync("Enter");
        await Assertions.Expect(page.Locator(".message.assistant:not(.writing)")).ToHaveCountAsync(1, new() { Timeout = 200_000 });
        await page.EvaluateAsync("location.hash = '#/models'");
        await row.Locator("[data-settings]").ClickAsync();
        await Assertions.Expect(said).ToHaveTextAsync("Loaded with 2,048 tokens, 32-bit chat memory, predicts one word at a time. Changes count from the next answer.", new() { Timeout = 20_000 });
        await Assertions.Expect(choices.Locator("[data-choice=kv]")).ToHaveValueAsync("32");
        await choices.ScrollIntoViewIfNeededAsync();
        await app.ShotAsync("choices-toy");

        await choices.Locator("[data-choice=reset]").ClickAsync();
        await Assertions.Expect(choices.Locator("[data-choice=kv]")).ToHaveValueAsync("0");
        await Assertions.Expect(choices.Locator("[data-choice=drafts]")).ToHaveValueAsync("0");
        await UntilAsync(() => app.Chosen(Toy) is null || app.Chosen(Toy) == ModelChoice.Automatic);
        app.AssertClean();
    }

    /// <summary>No test machine can load Qwen 4, so the page is told that it is there and how it was loaded. What a choice does to the engine is not tested here.</summary>
    [WindowFact]
    public async Task A_mixture_of_experts_has_a_setting_for_them_and_says_when_it_runs_from_the_file()
    {
        await using var app = await ToyWindow.OpenAsync(output, "models", instead: state => state with
        {
            Memory = 10_950_000_000,
            Models = [.. state.Models.Where(m => m.Name != Large).Select(m => m with { TooLarge = false }), new ModelState(Large, 36_616_810_784, true, true, Chat: 262_144) { Choice = new(262_144, 0, 4_000_000_000), Run = new(262_144, 16, true, 3_900_000_000, true) }],
        });
        var page = app.Page;
        var row = page.Locator($"#models [data-model='{Large}']");
        await Assertions.Expect(row.Locator("[data-from-file]")).ToContainTextAsync("This model is slow right now", new() { Timeout = 60_000 });
        await row.Locator("[data-settings]").ClickAsync();
        var choices = page.Locator($"[data-choices='{Large}']");
        await Assertions.Expect(choices.Locator("[data-choice=experts] option:checked")).ToHaveTextAsync("4 GB");
        await Assertions.Expect(choices.Locator("[data-choice=chat] option:checked")).ToHaveTextAsync("262,144 tokens");
        await Assertions.Expect(choices.Locator("[data-choice=chat] option").Last).ToHaveTextAsync("1,048,576 tokens");
        await Assertions.Expect(choices.GetByRole(AriaRole.Status)).ToHaveTextAsync("Loaded with 262,144 tokens, 16-bit chat memory, 3.9 GB for experts, predicts several words at once. Changes count from the next answer.");
        await row.EvaluateAsync("e => e.scrollIntoView({ block: 'start' })");
        await app.ShotAsync("choices-experts");
        await page.SetViewportSizeAsync(390, 1100);
        await Assertions.Expect(page.Locator("#sidebar")).Not.ToBeInViewportAsync(); // it slides away
        await row.EvaluateAsync("e => e.scrollIntoView({ block: 'start' })");
        await app.ShotAsync("choices-experts-narrow");
        Assert.Equal(0, await page.EvaluateAsync<int>("Math.max(...[document.documentElement, document.querySelector('main')].map(e => e.scrollWidth - e.clientWidth))"));
        app.AssertClean();
    }

    /// <summary>One wrong click would cost 36 GB of download.</summary>
    [WindowFact]
    public async Task A_large_model_is_deleted_only_after_a_question()
    {
        var there = true;
        await using var app = await ToyWindow.OpenAsync(output, "models", instead: state => state with { Models = [.. state.Models.Where(m => m.Name != Large), .. there ? new[] { new ModelState(Large, 36_616_810_784, true, true) } : []] });
        var page = app.Page;
        var asked = new List<string>();
        await page.RouteAsync(url => url.Contains("/brain/models") && url.Contains("Qwen4"), async route =>
        {
            lock (asked) asked.Add(route.Request.Method);
            there = false;
            await route.FulfillAsync(new() { Status = 204 });
        });
        var row = page.Locator($"#models [data-model='{Large}']");
        var bin = row.GetByRole(AriaRole.Button, new() { NameRegex = new("^Delete") });
        var question = page.Locator($"[data-delete='{Large}']");
        await bin.ClickAsync(new() { Timeout = 60_000 });
        await Assertions.Expect(question).ToContainTextAsync("You would have to download 36.6 GB again to use it.");
        await row.ScrollIntoViewIfNeededAsync();
        await app.ShotAsync("delete-asks");
        await question.GetByRole(AriaRole.Button, new() { Name = "Cancel" }).ClickAsync();
        await Assertions.Expect(question).ToHaveCountAsync(0);
        lock (asked) Assert.Empty(asked);
        await bin.ClickAsync();
        await question.Locator("[data-agree]").ClickAsync();
        await Assertions.Expect(row).ToHaveAttributeAsync("data-here", "no");
        await Assertions.Expect(question).ToHaveCountAsync(0);
        lock (asked) Assert.Equal(["DELETE"], asked);
        app.AssertClean();
    }

    static async Task UntilAsync(Func<bool> so)
    {
        for (var i = 0; i < 200 && !so(); i++) await Task.Delay(50);
        Assert.True(so());
    }
}
