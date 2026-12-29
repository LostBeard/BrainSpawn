using Microsoft.Playwright;

namespace BrainSpawn.Web.Tests;

/// <summary>The settings of one model, in a browser: the page keeps them, and the worker loads the model with them. With a real model of 1 MB on WebGPU.</summary>
public sealed class ChoicesTests(Site site) : IClassFixture<Site>
{
    const string Toy = "tinystories:260k";
    const string Kept = "localStorage.getItem('brainspawn.models.choices')";

    /// <param name="answers">How many there are in the chat then. A reload begins a new one.</param>
    static async Task AskAsync(IPage page, string text, int answers, bool agree = false)
    {
        await page.EvaluateAsync("location.hash = '#/'");
        await page.Locator("#composer").FillAsync(text);
        await page.Locator("#composer").PressAsync("Enter");
        if (agree) await page.Locator("#agree").ClickAsync();
        await Assertions.Expect(page.Locator(".message.assistant:not(.writing)")).ToHaveCountAsync(answers, new() { Timeout = 90_000 });
        await Assertions.Expect(page.Locator("#again")).ToBeVisibleAsync(new() { Timeout = 90_000 });
    }

    static async Task<ILocator> OpenAsync(IPage page)
    {
        await page.EvaluateAsync("location.hash = '#/models'");
        await page.Locator($"#models [data-model='{Toy}'] [data-settings]").ClickAsync(new() { Timeout = 30_000 });
        return page.Locator($"[data-choices='{Toy}']");
    }

    [Fact]
    public async Task What_is_chosen_for_a_model_is_what_the_worker_loads_it_with()
    {
        await using var app = await AppRig.OpenAsync(site);
        var page = app.Page;
        await page.Locator("#model").SelectOptionAsync(Toy);
        await AskAsync(page, "Tell me about a dog", 1, agree: true);

        var choices = await OpenAsync(page);
        var said = choices.GetByRole(AriaRole.Status);
        await Assertions.Expect(said).ToContainTextAsync("Loaded with 2,048 tokens, 16-bit chat memory"); // all it was made for
        Assert.Equal(["Automatic", "2,048 tokens"], await choices.Locator("[data-choice=chat] option").AllInnerTextsAsync());
        await Assertions.Expect(choices.Locator("[data-choice=reset]")).ToHaveCountAsync(0);
        await choices.Locator("[data-choice=kv]").SelectOptionAsync("32");
        await Assertions.Expect(choices.Locator("[data-choice=reset]")).ToBeVisibleAsync();
        await AskAsync(page, "And a cat", 2);
        choices = await OpenAsync(page);
        await Assertions.Expect(said).ToContainTextAsync("Loaded with 2,048 tokens, 32-bit chat memory");
        await app.ShotAsync("choices-web");

        // After a reload, too. No length but its own is on the toy's list, so a shorter one is put where the page keeps it.
        await page.EvaluateAsync($"localStorage.setItem('brainspawn.models.choices', {Kept}.replace(/\"chat\":\\d+/, '\"chat\":1024'))");
        Assert.Contains("\"chat\":1024", await page.EvaluateAsync<string>(Kept));
        await app.ReloadAsync();
        await AskAsync(page, "And a bird", 1);
        choices = await OpenAsync(page);
        await Assertions.Expect(choices.Locator("[data-choice=chat]")).ToHaveValueAsync("1024");
        await Assertions.Expect(said).ToContainTextAsync("Loaded with 1,024 tokens, 32-bit chat memory");

        await choices.Locator("[data-choice=reset]").ClickAsync();
        await Assertions.Expect(choices.Locator("[data-choice=chat]")).ToHaveValueAsync("0");
        await AskAsync(page, "And a fish", 2);
        await OpenAsync(page);
        await Assertions.Expect(said).ToContainTextAsync("Loaded with 2,048 tokens, 16-bit chat memory");
        app.AssertClean();
    }
}
