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
        await Assertions.Expect(page.Locator("#models > .switch").First).ToHaveAttributeAsync("data-model", Toy); // what is here comes first
        var choices = page.Locator($"[data-choices='{Toy}']");
        var said = choices.GetByRole(AriaRole.Status);
        await Assertions.Expect(said).ToHaveTextAsync("Changes count from the next answer.");
        await Assertions.Expect(choices.Locator("[data-choice=experts]")).ToHaveCountAsync(0); // it has none
        await Assertions.Expect(choices.Locator("[data-choice=reset]")).ToHaveCountAsync(0);
        Assert.Equal(["As in Settings", "2,048 tokens"], await choices.Locator("[data-choice=chat] option").AllInnerTextsAsync());

        await choices.Locator("[data-choice=chat]").SelectOptionAsync("2048");
        Assert.Equal(["8-bit", "16-bit", "32-bit"], await choices.Locator("[data-choice=kv] option").AllInnerTextsAsync());
        await choices.Locator("[data-choice=kv]").SelectOptionAsync("8");
        await UntilAsync(() => app.Chosen(Toy) is { KvBits: 8 });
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
        await Assertions.Expect(said).ToHaveTextAsync("Loaded with 2,048 tokens, 32-bit chat memory, predicts one word at a time. Changes count from the next answer. The model is loaded again for that, which can take a moment.", new() { Timeout = 20_000 });
        await Assertions.Expect(choices.Locator("[data-choice=kv]")).ToHaveValueAsync("32");
        await choices.ScrollIntoViewIfNeededAsync();
        await app.ShotAsync("choices-toy");

        await choices.Locator("[data-choice=reset]").ClickAsync();
        await Assertions.Expect(choices.Locator("[data-choice=kv]")).ToHaveValueAsync("0");
        await Assertions.Expect(choices.Locator("[data-choice=drafts]")).ToHaveValueAsync("0");
        await UntilAsync(() => app.Chosen(Toy) is null || app.Chosen(Toy) == ModelChoice.Automatic);
        app.AssertClean();
    }

    /// <summary>Seen by a tester on a laptop: the panel opened below the edge of the window, and nothing seemed to happen.</summary>
    [WindowFact]
    public async Task The_settings_of_a_model_come_into_view_when_they_open()
    {
        await using var app = await ToyWindow.OpenAsync(output, "models", 1000, 520);
        var row = app.Page.Locator($"#models [data-model='{Toy}']");
        await row.WaitForAsync(new() { Timeout = 60_000 });
        // The row at the lower edge, so that there is no room below it.
        await row.EvaluateAsync("row => row.scrollIntoView({ block: 'end' })");
        await row.Locator("[data-settings]").ClickAsync();
        var choices = app.Page.Locator($"[data-choices='{Toy}']");
        await choices.WaitForAsync();
        await UntilAsync(() => choices.EvaluateAsync<bool>("e => { const r = e.getBoundingClientRect(); return r.top >= 0 && r.bottom <= innerHeight + 1; }").GetAwaiter().GetResult());
        await app.ShotAsync("choices-in-view");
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
        await Assertions.Expect(choices.GetByRole(AriaRole.Status)).ToHaveTextAsync("Loaded with 262,144 tokens, 16-bit chat memory, 3.9 GB for experts, predicts several words at once. Changes count from the next answer. The model is loaded again for that, which can take a few minutes.");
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

    /// <summary>On a window of 1266 x 772 (Windows at 125 %) the name of a graphics card left the text beside it nine characters a line (found by Lore, 2026-12-29).</summary>
    [WindowFact]
    public async Task A_long_name_in_the_settings_leaves_the_text_its_room()
    {
        await using var window = await ToyWindow.OpenAsync(output, "settings", 1266, 772);
        await window.Page.Locator("#chip").WaitForAsync(new() { State = Microsoft.Playwright.WaitForSelectorState.Attached });
        await window.Page.EvaluateAsync("document.querySelector('#chip').selectedOptions[0].text = 'Automatic: NVIDIA GeForce RTX 2060 (CUDA)'");
        foreach (var (width, height) in new[] { (1266, 772), (1920, 1000), (900, 700), (390, 780) })
        {
            await window.Page.SetViewportSizeAsync(width, height);
            await window.Page.WaitForTimeoutAsync(300);
            var said = await window.Page.EvaluateAsync<double[]>("""
                () => { const box = document.querySelector('#chip'), row = box.closest('.switch'), text = row.querySelector('span'), h2 = [...document.querySelectorAll('.page-body > h2, .page-body > .group > h2')];
                    const [r, b, t] = [row, box, text].map(e => e.getBoundingClientRect()); return [t.width, b.right - r.right, b.width]; }
                """);
            output.WriteLine($"{width}: text {said[0]:0}, box {said[2]:0}, beyond the edge {said[1]:0}");
            Assert.True(said[0] >= 230, $"At {width} the text has {said[0]:0} pixels.");
            Assert.True(said[1] <= 1, $"At {width} the box goes {said[1]:0} pixels beyond the edge.");
            if (Environment.GetEnvironmentVariable("BRAINSPAWN_SHOTS") is { Length: > 0 } folder) await window.Page.ScreenshotAsync(new() { Path = Path.Combine(folder, $"settings-{width}.png") });
        }
        window.AssertClean();
    }
}
