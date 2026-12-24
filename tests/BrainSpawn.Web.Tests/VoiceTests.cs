using System.Text.Json;
using Microsoft.Playwright;

namespace BrainSpawn.Web.Tests;

/// <summary>On a device without a voice of its own there is nothing to test. Windows and macOS have some.</summary>
public sealed class VoiceFactAttribute : FactAttribute
{
    public VoiceFactAttribute() { if (!OperatingSystem.IsWindows() && !OperatingSystem.IsMacOS()) Skip = "Needs a device with voices."; }
}

/// <summary>Reading aloud, with the real voices of this device. They speak at volume 0: they do not go through the browser's sound, which the tests mute.</summary>
public sealed class VoiceTests(Site site) : IClassFixture<Site>
{
    const string Answer = """
        ## Bread, *simply*

        Mix **flour** and water. Let it rest, see [this page](https://example.com/bread) or https://example.com/x for more.

        - Knead it
        - Bake it at 200 °C

        ```python
        print("not a word")
        ```

        $$\int_0^1 x^2 dx$$

        | Flour | Water |
        |---|---|
        | 500 g | 300 g |

        Use `yeast` too.
        """;

    static async Task<AppRig> OpenAsync(Site site, bool phone = false)
    {
        var app = await AppRig.OpenAsync(site, "", phone ? ColorScheme.Light : ColorScheme.Dark, phone ? 390 : 1280, phone ? 780 : 860, phone);
        await app.Context.AddInitScriptAsync("""
            window.spoken = [];
            const speak = speechSynthesis.speak;
            speechSynthesis.speak = function (words) { words.volume = 0; spoken.push({ text: words.text, voice: words.voice?.name }); return speak.call(this, words); };
            const voices = speechSynthesis.getVoices;
            speechSynthesis.getVoices = function () {
                const all = voices.call(this);
                if (window.sessionStorage.elsewhere) Object.defineProperty(all[0], 'localService', { value: false });
                return all;
            };
            """);
        await app.Page.EvaluateAsync("""
            async chat => {
                const folder = await (await navigator.storage.getDirectory()).getDirectoryHandle('chats', { create: true });
                const file = await (await folder.getFileHandle('bread.json', { create: true })).createWritable();
                await file.write(chat);
                await file.close();
            }
            """, JsonSerializer.Serialize(new { id = "bread", title = "Bread", updated = "2026-12-20T10:00:00Z", messages = new[] { new { role = "user", text = "How do I bake bread?" }, new { role = "assistant", text = Answer } } }));
        await app.ReloadAsync();
        return app;
    }

    sealed record Said(string Text, string? Voice);
    static async Task<Said[]> SpokenAsync(IPage page) => JsonSerializer.Deserialize<Said[]>(await page.EvaluateAsync<string>("JSON.stringify(spoken)"), JsonSerializerOptions.Web)!;

    [VoiceFact]
    public async Task An_answer_is_read_aloud_without_its_code_and_stops_when_asked()
    {
        await using var app = await OpenAsync(site);
        var page = app.Page;
        await page.Locator(".chats a").ClickAsync();
        var read = page.Locator(".read-button");
        await Assertions.Expect(read).ToHaveAttributeAsync("aria-label", "Read the answer aloud");
        await read.ClickAsync();
        await Assertions.Expect(read).ToHaveAttributeAsync("aria-label", "Stop reading");
        await app.ShotAsync("read-aloud");
        await Assertions.Expect(read).ToHaveAttributeAsync("aria-label", "Read the answer aloud", new() { Timeout = 60_000 });
        Assert.Equal(["Bread, simply", "Mix flour and water. Let it rest, see this page or for more.", "Knead it", "Bake it at 200 °C", "Flour", "Water", "500 g", "300 g", "Use yeast too."], (await SpokenAsync(page)).Select(s => s.Text));

        await read.ClickAsync();
        await Assertions.Expect(read).ToHaveAttributeAsync("aria-label", "Stop reading");
        await read.ClickAsync();
        await Assertions.Expect(read).ToHaveAttributeAsync("aria-label", "Read the answer aloud");
        var before = (await SpokenAsync(page)).Length;
        await page.WaitForTimeoutAsync(1500);
        Assert.Equal((before, false), ((await SpokenAsync(page)).Length, await page.EvaluateAsync<bool>("speechSynthesis.speaking")));

        await read.ClickAsync(); // whoever leaves has heard enough
        await page.EvaluateAsync("location.hash = '#/settings'");
        await Assertions.Expect(page.Locator("#voices")).ToBeVisibleAsync();
        await page.WaitForFunctionAsync("!speechSynthesis.speaking");
        app.AssertClean();
    }

    [VoiceFact]
    public async Task A_voice_that_sends_the_text_away_is_not_offered()
    {
        await using var app = await OpenAsync(site);
        var page = app.Page;
        var all = await page.EvaluateAsync<string[]>("speechSynthesis.getVoices().map(v => v.name)");
        await page.EvaluateAsync("location.hash = '#/settings'");
        await Assertions.Expect(page.Locator("#voice option")).ToHaveCountAsync(all.Length + 1); // and "What suits your language"
        await page.EvaluateAsync("sessionStorage.elsewhere = 'yes'");
        await app.ReloadAsync();
        await Assertions.Expect(page.Locator("#voice option")).ToHaveCountAsync(all.Length);
        await Assertions.Expect(page.Locator("#voice")).Not.ToContainTextAsync(all[0]);
        app.AssertClean();
    }

    /// <summary>Each assistant can have a voice of its own, and read without being asked.</summary>
    [VoiceFact]
    public async Task An_assistant_answers_in_its_own_voice()
    {
        await using var app = await OpenAsync(site, phone: true);
        var page = app.Page;
        await page.EvaluateAsync("location.hash = '#/settings'");
        var ids = await page.Locator("#voice option").EvaluateAllAsync<string[]>("all => all.map(o => o.value).filter(v => v)");
        var name = await page.EvaluateAsync<string>("id => speechSynthesis.getVoices().find(v => v.voiceURI === id).name", ids[^1]);
        await app.ShotAsync("voice-settings-phone");
        await page.Locator("#voice").SelectOptionAsync(ids[0]);
        await page.Locator("#voice-try").ClickAsync();
        await Assertions.Expect(page.Locator("#voice-try")).ToHaveTextAsync("Stop");
        await page.Locator("#voice-try").ClickAsync();
        await Assertions.Expect(page.Locator("#voice-try")).ToHaveTextAsync("Listen");

        await page.EvaluateAsync("location.hash = '#/assistants/new'");
        await page.Locator("#assistant-name").FillAsync("Vera");
        await page.Locator("#assistant-model").SelectOptionAsync("tinystories:260k");
        await page.Locator("#assistant-learns").UncheckAsync();
        await page.Locator("#assistant-voice").SelectOptionAsync(ids[^1]);
        await page.Locator("#assistant-reads").CheckAsync();
        await page.Locator("#assistant-reads").ScrollIntoViewIfNeededAsync();
        await app.ShotAsync("assistant-voice-phone");
        await page.Locator("#assistant-save").ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Chat with Vera" }).ClickAsync();
        await page.EvaluateAsync("spoken.length = 0");
        await page.Locator("#composer").FillAsync("Tell me about a dog");
        await page.Locator("#composer").PressAsync("Enter");
        await page.Locator("#agree").ClickAsync();
        await Assertions.Expect(page.Locator(".read-button")).ToHaveAttributeAsync("aria-label", "Stop reading", new() { Timeout = 90_000 });
        Assert.Equal(name, (await SpokenAsync(page))[0].Voice);
        await page.Locator("#composer").FillAsync("And a cat"); // the next question ends it
        await page.Locator("#composer").PressAsync("Enter");
        await page.WaitForFunctionAsync("!speechSynthesis.speaking");
        app.AssertClean();
    }
}
