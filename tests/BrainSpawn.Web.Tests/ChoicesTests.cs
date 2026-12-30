using Microsoft.Playwright;

namespace BrainSpawn.Web.Tests;

/// <summary>The settings of one model, in a browser: the page keeps them, and the worker loads the model with them. With a real model of 1 MB on WebGPU.</summary>
public sealed class ChoicesTests(Site site, Xunit.Abstractions.ITestOutputHelper output) : IClassFixture<Site>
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
        await Assertions.Expect(page.Locator(".message.assistant:not(.writing)")).ToHaveCountAsync(answers, new() { Timeout = 180_000 });
        await Assertions.Expect(page.Locator("#again")).ToBeVisibleAsync(new() { Timeout = 180_000 });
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

    /// <summary>The longest chat that a model was made for may be too much for a device, and nobody knows before trying. Then the page says so in words, and works again when the choice is taken back.</summary>
    [RealChipFact]
    public async Task The_longest_chat_is_answered_or_the_page_says_why_not_and_goes_on()
    {
        const string Real = "qwen3:0.6b-q8_0";
        await using var app = await AppRig.OpenOnDiskAsync(site);
        var page = app.Page;
        await page.Locator("#model").SelectOptionAsync(Real);
        if (await page.Locator("#think").GetAttributeAsync("aria-pressed") == "true") await page.Locator("#think").ClickAsync();
        output.WriteLine("automatic: " + await AskNewAsync(agree: true));
        await ChooseAsync(async choices =>
        {
            await choices.Locator("[data-choice=chat]").SelectOptionAsync("40960");
            await Assertions.Expect(choices.Locator("[data-choice=reset]")).ToBeVisibleAsync();
        });
        var most = await AskNewAsync();
        output.WriteLine("40,960 tokens: " + most);
        await app.ShotAsync("choices-longest");
        await ChooseAsync(async choices =>
        {
            output.WriteLine(await choices.GetByRole(AriaRole.Status).InnerTextAsync());
            await choices.Locator("[data-choice=reset]").ClickAsync();
            await Assertions.Expect(choices.Locator("[data-choice=chat]")).ToHaveValueAsync("0");
        });
        var again = await AskNewAsync();
        output.WriteLine("automatic again: " + again);
        Assert.StartsWith("answer", again);
        if (!most.StartsWith("answer")) Assert.Contains("memory", most); // in words that say what to do

        async Task ChooseAsync(Func<ILocator, Task> choose)
        {
            await page.EvaluateAsync("location.hash = '#/models'");
            await page.Locator($"#models [data-model='{Real}'] [data-settings]").ClickAsync(new() { Timeout = 30_000 });
            await choose(page.Locator($"[data-choices='{Real}']"));
        }

        async Task<string> AskNewAsync(bool agree = false)
        {
            await page.EvaluateAsync("location.hash = '#/'");
            await page.Locator(".sidebar .item[href='#/']").ClickAsync();
            await page.Locator("#composer").FillAsync("What is the capital of France? Answer with one word.");
            var clock = System.Diagnostics.Stopwatch.StartNew();
            await page.Locator("#composer").PressAsync("Enter");
            if (agree) await page.Locator("#agree").ClickAsync();
            await VoiceTests.UntilAsync(app, "document.querySelectorAll('.message.assistant:not(.writing) .under').length === 1 || document.querySelector('#chat-error') !== null", 400);
            var wrong = await page.Locator("#chat-error").CountAsync() > 0;
            return $"{(wrong ? "error" : "answer")} after {clock.Elapsed.TotalSeconds:0.0} s: {await (wrong ? page.Locator("#chat-error") : page.Locator(".message.assistant .prose").Last).InnerTextAsync()}";
        }
    }

    /// <summary>With a real model on this machine's own chip. A model starts with 4,096 tokens and gets more when a chat needs more, so the beginning of a long message is known. A length that the user chose stays, and then it is not.</summary>
    [RealChipFact]
    public async Task A_chat_grows_when_it_needs_to_and_a_chosen_length_stays()
    {
        const string Real = "qwen3:0.6b-q8_0";
        await using var app = await AppRig.OpenOnDiskAsync(site);
        var page = app.Page;
        await page.Locator("#model").SelectOptionAsync(Real);
        if (await page.Locator("#think").GetAttributeAsync("aria-pressed") == "true") await page.Locator("#think").ClickAsync();
        var things = new[] { "harbor", "garden", "library", "station", "bakery", "museum", "bridge" };
        var filler = string.Join('\n', Enumerable.Range(1, 260).Select(i => $"Note {i}: the {things[i % 7]} was quiet, and {i % 13 + 2} people walked past it."));
        var question = $"The password is MANGO.\n\n{filler}\n\nWhat is the password that was given at the very beginning? Answer with one word.";

        await page.Locator("#chat-settings-button").ClickAsync();
        await page.Locator("#temperature").FillAsync("0"); // the same answer every time: a model as small as this one is wrong now and then
        await page.Locator("#chat-settings-button").ClickAsync();
        var grown = await AskNewAsync("automatic", 1, agree: true);
        await Assertions.Expect(page.GetByText("Your message may be too long")).ToHaveCountAsync(0);
        await page.EvaluateAsync("location.hash = '#/models'");
        await page.Locator($"#models [data-model='{Real}'] [data-settings]").ClickAsync(new() { Timeout = 30_000 });
        var choices = page.Locator($"[data-choices='{Real}']");
        await Assertions.Expect(choices.GetByRole(AriaRole.Status)).ToContainTextAsync(new System.Text.RegularExpressions.Regex("Loaded with (8,192|16,384) tokens")); // the message and the room for an answer
        Assert.Contains("MANGO", grown, StringComparison.OrdinalIgnoreCase);
        await choices.Locator("[data-choice=chat]").SelectOptionAsync("4096");
        await Assertions.Expect(choices.Locator("[data-choice=reset]")).ToBeVisibleAsync();

        var chosen = await AskNewAsync("4,096 tokens", 1);
        Assert.DoesNotContain("MANGO", chosen, StringComparison.OrdinalIgnoreCase); // or the rest shows nothing
        await Assertions.Expect(page.GetByText("Your message may be too long")).ToHaveCountAsync(1);
        await page.EvaluateAsync("location.hash = '#/models'");
        await page.Locator($"#models [data-model='{Real}'] [data-settings]").ClickAsync(new() { Timeout = 30_000 });
        await Assertions.Expect(choices.GetByRole(AriaRole.Status)).ToContainTextAsync("Loaded with 4,096 tokens");
        app.AssertClean();

        async Task<string> AskNewAsync(string what, int answers, bool agree = false)
        {
            await page.EvaluateAsync("location.hash = '#/'");
            await page.Locator(".sidebar .item[href='#/']").ClickAsync();
            await page.Locator("#composer").FillAsync(question);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            await page.Locator("#composer").PressAsync("Enter");
            if (agree) await page.Locator("#agree").ClickAsync();
            await VoiceTests.UntilAsync(app, $"document.querySelectorAll('.message.assistant:not(.writing) .under').length === {answers} || document.querySelector('#chat-error') !== null", 600);
            if (await page.Locator("#chat-error").CountAsync() > 0) Assert.Fail($"{what}: {await page.Locator("#chat-error").InnerTextAsync()}\n{app.Story}");
            var answer = await page.Locator(".message.assistant .prose").Last.InnerTextAsync();
            output.WriteLine($"{what}: \"{answer}\" after {clock.Elapsed.TotalSeconds:0.0} s. {await page.Locator(".message.assistant .under").Last.InnerTextAsync()}");
            return answer;
        }
    }
}
