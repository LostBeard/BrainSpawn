using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Playwright;
using Xunit.Abstractions;

namespace BrainSpawn.Web.Tests;

/// <summary>On a device without a voice of its own there is nothing to test. Windows and macOS have some.</summary>
public sealed class VoiceFactAttribute : FactAttribute
{
    public VoiceFactAttribute() { if (!OperatingSystem.IsWindows() && !OperatingSystem.IsMacOS()) Skip = "Needs a device with voices."; }
}

/// <summary>Reading aloud, with the real voices of this device. They speak at volume 0: they do not go through the browser's sound, which the tests mute.</summary>
public sealed class VoiceTests(Site site, ITestOutputHelper output) : IClassFixture<Site>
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
        await PutChatAsync(app, Answer);
        return app;
    }

    /// <summary>A chat with one answer.</summary>
    static async Task PutChatAsync(AppRig app, string answer)
    {
        await app.Page.EvaluateAsync("""
            async chat => {
                const folder = await (await navigator.storage.getDirectory()).getDirectoryHandle('chats', { create: true });
                const file = await (await folder.getFileHandle('bread.json', { create: true })).createWritable();
                await file.write(chat);
                await file.close();
            }
            """, JsonSerializer.Serialize(new { id = "bread", title = "Bread", updated = "2026-12-20T10:00:00Z", messages = new[] { new { role = "user", text = "How do I bake bread?" }, new { role = "assistant", text = answer } } }));
        await app.ReloadAsync();
    }

    sealed record Said(string Text, string? Voice);
    static async Task<Said[]> SpokenAsync(IPage page) => JsonSerializer.Deserialize<Said[]>(await page.EvaluateAsync<string>("JSON.stringify(spoken)"), JsonSerializerOptions.Web)!;

    /// <summary>Without a sound device, for example. Nothing happened then, and nobody was told.</summary>
    [VoiceFact]
    public async Task A_voice_of_the_device_that_does_not_work_is_said_to_the_user()
    {
        await using var app = await OpenAsync(site);
        var page = app.Page;
        await page.Locator(".chats a").ClickAsync();
        await page.EvaluateAsync("""
            window.tried = 0;
            speechSynthesis.speak = words => { tried++; setTimeout(() => words.dispatchEvent(new SpeechSynthesisErrorEvent('error', { utterance: words, error: 'synthesis-failed' })), 5); };
            0
            """);
        await page.Locator(".read-button").ClickAsync();
        await Assertions.Expect(page.Locator(".message.assistant [role=alert]")).ToHaveTextAsync(new Regex("^Couldn't read the answer aloud\\. The voice .+ didn't work\\. Check your sound device, or choose another voice in Settings\\.$"));
        await Assertions.Expect(page.Locator(".read-button")).ToHaveAttributeAsync("aria-label", "Read the answer aloud");
        Assert.Equal(1, await page.EvaluateAsync<int>("tried")); // and not once for each part
        await app.ShotAsync("read-aloud-failed");
        app.AssertClean();
    }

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
        await Assertions.Expect(page.Locator("#voice option")).ToHaveCountAsync(all.Length + 1); // and "Match my language"
        await page.EvaluateAsync("sessionStorage.elsewhere = 'yes'");
        await app.ReloadAsync();
        await Assertions.Expect(page.Locator("#voice option")).ToHaveCountAsync(all.Length);
        await Assertions.Expect(page.Locator("#voice")).Not.ToContainTextAsync(all[0]);
        app.AssertClean();
    }

    /// <summary>Its model is 154 MB, and nothing is downloaded unasked. What the user has agreed to can be watched and stopped.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Dictation_asks_before_it_downloads_its_model(bool phone)
    {
        await using var app = await OpenAsync(site, phone);
        var page = app.Page;
        await app.GiveRoomAsync(2_000_000_000);
        var asked = new List<string>();
        page.Context.Request += (_, r) => { lock (asked) if (r.Url.Contains("whisper")) asked.Add(r.Url); };
        await page.Locator("#dictate").ClickAsync();
        await Assertions.Expect(page.Locator("#dictation-title")).ToHaveTextAsync("Download Whisper tiny (154 MB) to dictate?");
        await app.ShotAsync("dictation-ask" + (phone ? "-phone" : ""));
        await page.Locator("#dictation-close").ClickAsync();
        await Assertions.Expect(page.Locator("#dictation-card")).ToHaveCountAsync(0);
        lock (asked) Assert.Empty(asked);

        await page.Locator("#dictate").ClickAsync();
        await page.Locator("#dictation-agree").ClickAsync();
        await Assertions.Expect(page.Locator("#dictation-title")).ToHaveTextAsync("Whisper tiny is being downloaded");
        await page.EvaluateAsync("location.hash = '#/models'");
        var row = page.Locator("#helper-models [data-model='whisper-tiny']");
        await row.GetByRole(AriaRole.Button, new() { Name = "Stop" }).ClickAsync();
        await Assertions.Expect(row.GetByRole(AriaRole.Button, new() { NameRegex = new("^(Download|Continue)$") })).ToBeVisibleAsync();
        await row.ScrollIntoViewIfNeededAsync();
        await app.ShotAsync("dictation-model" + (phone ? "-phone" : ""));
        string[] helpers = ["flux2-klein", "sd-turbo", "ltx-video", "trellis2", "kokoro-82m", "zipvoice-distill", "whisper-tiny"]; // not the one that searches: only other programs use that, and they cannot ask a page
        Assert.Equal(helpers, await page.Locator("#helper-models .switch").EvaluateAllAsync<string[]>("all => all.map(one => one.dataset.model)"));

        await page.EvaluateAsync("location.hash = '#/settings'");
        await page.Locator("#dictation-language").SelectOptionAsync("de");
        await app.ReloadAsync();
        await Assertions.Expect(page.Locator("#dictation-language")).ToHaveValueAsync("de");
        app.AssertClean();
    }

    /// <summary>They are offered where a voice is chosen. Until their model is here, no list has them and nothing of it is downloaded.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Natural_voices_are_offered_and_downloaded_only_when_asked(bool phone)
    {
        await using var app = await OpenAsync(site, phone);
        var page = app.Page;
        await app.GiveRoomAsync(2_000_000_000);
        var asked = new List<string>();
        page.Context.Request += (_, r) => { lock (asked) if (r.Url.Contains("Kokoro", StringComparison.OrdinalIgnoreCase)) asked.Add(r.Url); };
        await page.EvaluateAsync("location.hash = '#/settings'");
        await app.ReloadAsync(); // whoever begins with this page finds them, too
        var row = page.Locator("#natural-voices .switch");
        await Assertions.Expect(row).ToContainTextAsync("340 MB");
        await Assertions.Expect(page.Locator("#voice optgroup[label='Natural voices']")).ToHaveCountAsync(0);
        await row.ScrollIntoViewIfNeededAsync();
        await app.ShotAsync("natural-voices" + (phone ? "-phone" : ""));
        lock (asked) Assert.Empty(asked);

        await row.GetByRole(AriaRole.Button, new() { Name = "Download" }).ClickAsync();
        await Assertions.Expect(row.Locator("[role=status]")).ToContainTextAsync(new System.Text.RegularExpressions.Regex("[1-9][0-9]* (MB )?of 340 MB"), new() { Timeout = 60_000 });
        await row.GetByRole(AriaRole.Button, new() { Name = "Stop" }).ClickAsync();
        await Assertions.Expect(row.GetByRole(AriaRole.Button, new() { NameRegex = new("^(Download|Continue)$") })).ToBeVisibleAsync();
        app.AssertClean();
    }

    /// <summary>The engine of the browser itself says a sentence, and the page plays it. That the words can be understood is checked in the desktop app, where Whisper writes them down.</summary>
    [RealChipFact]
    public async Task A_natural_voice_says_a_sentence_in_the_browser()
    {
        await using var app = await AppRig.OpenOnDiskAsync(site);
        const string Bread = "Mix the flour with the water and a little salt. Let the dough rest for half an hour, and clean the table while you wait. Then fold it four times, cover it with a cloth, and leave it in a warm place until it is twice as large.";
        await PutChatAsync(app, Bread + "\n\n" + Bread.Replace("flour", "second flour"));
        var page = app.Page;
        await page.EvaluateAsync("location.hash = '#/settings'");
        var row = page.Locator("#natural-voices .switch");
        await row.GetByRole(AriaRole.Button, new() { NameRegex = new("^(Download|Continue)$") }).ClickAsync();
        await UntilAsync(app, "document.querySelector('#natural-voices .switch').dataset.here === 'yes'", 600);
        await page.EvaluateAsync(Played + "; 0");
        await page.Locator("#voice").SelectOptionAsync("kokoro:bf_emma");
        await page.Locator("#voice-try").ClickAsync();
        await Assertions.Expect(page.Locator("#voice-try")).ToHaveTextAsync("Stop");
        await UntilAsync(app, "document.querySelector('#voice-try').innerText === 'Listen'", 240);
        Assert.InRange(await page.EvaluateAsync<double>("played.reduce((n, p) => n + p.length, 0) / 24000"), 1.5, 8);
        await Assertions.Expect(page.Locator("#voices [role=alert]")).ToHaveCountAsync(0);
        await app.ShotAsync("natural-voice-chosen");

        await page.EvaluateAsync("played.length = playedAt.length = 0; 0");
        await page.Locator(".chats a").ClickAsync();
        var read = page.Locator(".read-button");
        await page.EvaluateAsync("window.asked = performance.now(); 0");
        await read.ClickAsync();
        await Assertions.Expect(read).ToHaveAttributeAsync("aria-label", "Stop reading");
        await UntilAsync(app, "document.querySelector('.read-button').ariaLabel === 'Read the answer aloud'", 240);
        await Assertions.Expect(page.Locator(".message [role=alert]")).ToHaveCountAsync(0);
        output.WriteLine(await page.EvaluateAsync<string>("""
            played.map((p, i) => `part ${i + 1}: ${(p.length / 24000).toFixed(1)} s of sound, ${((playedAt[i] - (i ? playedAt[i - 1] + played[i - 1].length / 24 : asked)) / 1000).toFixed(1)} s of silence before it`).join('\n') + '\npace ' + localStorage['brainspawn.voice.pace']
            """));
        foreach (var line in app.Story.Split('\n').Where(l => l.Contains("[voice] kokoro '"))) output.WriteLine(line[..Math.Min(line.Length, 200)]);
        Assert.InRange(await page.EvaluateAsync<double>("played.reduce((n, p) => n + p.length, 0) / 24000"), 20, 45);
        app.AssertClean();
    }

    /// <summary>Looks again and again: a remote browser is closed when nothing is asked of it for some minutes. A failure tells what the page has said.</summary>
    internal static async Task UntilAsync(AppRig app, string right, int seconds)
    {
        for (var clock = System.Diagnostics.Stopwatch.StartNew(); !await app.Page.EvaluateAsync<bool>(right); await Task.Delay(1000))
            Assert.True(clock.Elapsed.TotalSeconds < seconds, $"Not after {seconds} s: {right}\n{await app.Page.EvaluateAsync<string>("document.querySelector('main')?.innerText ?? document.body.innerText")}\n{app.Story}");
    }

    /// <summary>Keeps what the page plays. It is still heard, unless the test's browser is muted.</summary>
    const string Played = """
        window.played = [];
        window.playedAt = [];
        const start = AudioBufferSourceNode.prototype.start;
        AudioBufferSourceNode.prototype.start = function (...when) { played.push(this.buffer.getChannelData(0).slice()); playedAt.push(performance.now()); return start.apply(this, when); }
        """;

    /// <summary>The engine of the browser itself, with a microphone that plays a recording. A blocked microphone is said in words.</summary>
    [RealChipFact]
    public async Task What_is_said_is_written_into_the_message_box()
    {
        await using var app = await AppRig.OpenOnDiskAsync(site);
        var page = app.Page;
        await page.Locator("#dictate").ClickAsync();
        await page.Locator("#dictation-agree").ClickAsync();
        await Assertions.Expect(page.Locator("#dictation-card")).ToContainTextAsync("Ready to listen", new() { Timeout = 600_000 });
        await page.Locator("#dictate").ClickAsync();
        await Assertions.Expect(page.Locator("#dictation-card")).ToContainTextAsync("The microphone is blocked.");
        await app.Context.GrantPermissionsAsync(["microphone"]);
        await page.Locator("#dictate").ClickAsync();
        await page.Locator("#dictate-done").WaitForAsync();
        await page.WaitForTimeoutAsync(4_000);
        await app.ShotAsync("dictation-listening");
        await page.SetViewportSizeAsync(360, 740);
        await page.WaitForTimeoutAsync(600); // the sidebar slides away
        await app.ShotAsync("dictation-listening-phone");
        await page.Locator("#dictate-done").ClickAsync();
        await Assertions.Expect(page.Locator("#dictate-writing")).ToBeVisibleAsync();
        await app.ShotAsync("dictation-writing-phone");
        await Assertions.Expect(page.Locator("#composer")).ToHaveValueAsync(new System.Text.RegularExpressions.Regex("^Good morning, the bread is ready"), new() { Timeout = 300_000 });
        await app.ShotAsync("dictation-done");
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
        await Assertions.Expect(page.Locator(".read-button")).ToHaveAttributeAsync("aria-label", "Stop reading", new() { Timeout = 180_000 });
        Assert.Equal(name, (await SpokenAsync(page))[0].Voice);
        await page.Locator("#composer").FillAsync("And a cat"); // the next question ends it
        await page.Locator("#composer").PressAsync("Enter");
        await page.WaitForFunctionAsync("!speechSynthesis.speaking");
        app.AssertClean();
    }
}
