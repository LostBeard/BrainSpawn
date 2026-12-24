using Microsoft.Playwright;

namespace BrainSpawn.Web.Tests;

/// <summary>Real chats with a real model: the 1 MB story toy, downloaded from Hugging Face, which even an emulated graphics chip can run.</summary>
public class ChatTests(Site site) : IClassFixture<Site>
{
    const string Toy = "tinystories:260k";
    static readonly LocatorAssertionsToBeVisibleOptions Slow = new() { Timeout = 90_000 };

    static async Task<AppRig> OpenWithToyAsync(Site site, ColorScheme scheme = ColorScheme.Dark, bool phone = false)
    {
        var app = await AppRig.OpenAsync(site, "", scheme, phone ? 390 : 1280, phone ? 780 : 860, phone);
        await app.Page.Locator("#model").SelectOptionAsync(Toy);
        return app;
    }

    static async Task AskAsync(AppRig app, string text)
    {
        await app.Page.Locator("#composer").FillAsync(text);
        await app.Page.Locator("#composer").PressAsync("Enter");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_chat_is_answered_saved_and_there_after_a_reload(bool phone)
    {
        await using var app = await OpenWithToyAsync(site, phone ? ColorScheme.Light : ColorScheme.Dark, phone);
        await app.ShotAsync($"chat-empty-{(phone ? "phone" : "desktop")}");
        await AskAsync(app, "Tell me about a dog");
        await Assertions.Expect(app.Page.Locator("#consent")).ToContainTextAsync("Download Story toy (1 MB)?");
        await app.ShotAsync($"chat-consent-{(phone ? "phone" : "desktop")}");
        await app.Page.Locator("#agree").ClickAsync();
        var answer = app.Page.Locator(".message.assistant:not(.writing) .prose");
        await Assertions.Expect(app.Page.Locator("#again")).ToBeVisibleAsync(Slow);
        Assert.True((await answer.InnerTextAsync()).Length > 40, "The answer is almost empty.");
        await Assertions.Expect(app.Page.Locator(".under .note")).ToContainTextAsync("tokens/s");
        await Assertions.Expect(app.Page.Locator("#composer")).ToHaveValueAsync("");
        await app.ShotAsync($"chat-answer-{(phone ? "phone" : "desktop")}");
        var text = await answer.InnerTextAsync();

        await app.Page.ReloadAsync();
        await app.Page.Locator(".shell").WaitForAsync();
        if (phone) await app.Page.Locator(".topbar .only-small").ClickAsync();
        await app.Page.Locator(".chats a", new() { HasText = "Tell me about a dog" }).ClickAsync();
        await Assertions.Expect(app.Page.Locator(".bubble")).ToHaveTextAsync("Tell me about a dog");
        Assert.Equal(text, await answer.InnerTextAsync());
        await app.Page.Locator("#composer").FillAsync("And a cat"); // agreed once, so no second question
        await app.Page.Locator("#send").ClickAsync();
        await Assertions.Expect(app.Page.Locator(".message.assistant:not(.writing) .prose")).ToHaveCountAsync(2, new() { Timeout = 90_000 });
        await Assertions.Expect(app.Page.Locator("#consent")).ToHaveCountAsync(0);
        app.AssertClean();
    }

    /// <summary>
    /// What the app promises about the internet: nothing before the user agrees, then only the agreed model, from the two places that are named.
    /// Asking for a picture is the hard case, because SpawnDev.AI can load an image model of 681 MB for it all by itself.
    /// </summary>
    [Fact]
    public async Task Only_what_the_user_agreed_to_is_downloaded()
    {
        using var outside = new Outside();
        await using var app = await AppRig.OpenAsync(site, outside: outside);
        await app.Page.Locator("#model").SelectOptionAsync(Toy);
        await AskAsync(app, "Draw me a picture of a cat");
        await Assertions.Expect(app.Page.Locator("#agree")).ToBeVisibleAsync();
        await Task.Delay(3000); // time for anything that should not happen
        Assert.Empty(outside.Received);
        await app.Page.Locator("#agree").ClickAsync();
        await Assertions.Expect(app.Page.Locator("#again")).ToBeVisibleAsync(new() { Timeout = 60_000 });
        var servers = outside.Received;
        Assert.All(servers.Keys, name => Assert.Matches(@"^(models\.spawndev\.com|huggingface\.co|.+\.hf\.co)$", name));
        Assert.InRange(servers.Values.Sum(), 1_000_000, 3_000_000);
        app.AssertClean();
    }

    [Fact]
    public async Task Stop_ends_an_answer_and_keeps_what_was_written()
    {
        await using var app = await OpenWithToyAsync(site);
        await AskAsync(app, "Tell me a very long story");
        await app.Page.Locator("#agree").ClickAsync();
        await Assertions.Expect(app.Page.Locator(".writing")).ToBeVisibleAsync(Slow);
        await app.Page.Locator("#stop").ClickAsync();
        await Assertions.Expect(app.Page.Locator(".under .note")).ToContainTextAsync("stopped", new() { Timeout = 15_000 });
        await Assertions.Expect(app.Page.Locator("#send")).ToBeVisibleAsync();
        Assert.NotEmpty((await app.Page.Locator(".message.assistant .prose").InnerTextAsync()).Trim());
        app.AssertClean();
    }

    /// <summary>Otherwise the question stands there alone, and the only way on is to type it again.</summary>
    [Fact]
    public async Task A_question_without_an_answer_can_be_asked_again_also_after_a_reload()
    {
        await using var app = await OpenWithToyAsync(site);
        await AskAsync(app, "Tell me about a dog");
        await app.Page.Locator("#agree").ClickAsync();
        await app.Page.Locator("#stop").ClickAsync(); // while it downloads and loads
        var unanswered = app.Page.Locator("#unanswered");
        await Assertions.Expect(unanswered).ToContainTextAsync("You stopped it before the first word.", new() { Timeout = 30_000 });
        await app.ShotAsync("chat-unanswered");

        await app.Page.ReloadAsync();
        await app.Page.Locator(".chats a", new() { HasText = "Tell me about a dog" }).ClickAsync();
        await Assertions.Expect(unanswered).ToContainTextAsync("This question was not answered.");
        await unanswered.GetByRole(AriaRole.Button, new() { Name = "Try again" }).ClickAsync();
        await Assertions.Expect(unanswered).ToHaveCountAsync(0);
        await Assertions.Expect(app.Page.Locator("#again")).ToBeVisibleAsync(Slow);
        await Assertions.Expect(app.Page.Locator(".bubble")).ToHaveCountAsync(1);
        await Assertions.Expect(unanswered).ToHaveCountAsync(0);
        app.AssertClean();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Thinking_first_is_offered_for_models_that_can_and_the_choice_is_kept(bool phone)
    {
        await using var app = await AppRig.OpenAsync(site, scheme: phone ? ColorScheme.Light : ColorScheme.Dark, width: phone ? 360 : 1280, height: phone ? 740 : 860, phone: phone);
        var (page, think) = (app.Page, app.Page.Locator("#think"));
        await page.Locator("#model").SelectOptionAsync("tinystories:260k");
        await Assertions.Expect(think).ToHaveCountAsync(0);
        await page.Locator("#model").SelectOptionAsync("qwen3:0.6b-q8_0");
        await Assertions.Expect(think).ToHaveAttributeAsync("aria-pressed", "false");
        await think.ClickAsync();
        await Assertions.Expect(think).ToHaveAttributeAsync("aria-pressed", "true");
        await app.ShotAsync($"think-first-{(phone ? "phone" : "desktop")}");
        Assert.Equal(0, await page.EvaluateAsync<int>("document.documentElement.scrollWidth - document.documentElement.clientWidth"));
        await page.ReloadAsync();
        await Assertions.Expect(think).ToHaveAttributeAsync("aria-pressed", "true");
        await think.ClickAsync();
        await Assertions.Expect(think).ToHaveAttributeAsync("aria-pressed", "false");
        app.AssertClean();
    }

    /// <summary>When a model always takes the likeliest word, it says the same again. So a change in the answer shows that a setting has reached it.</summary>
    [Fact]
    public async Task The_chat_settings_reach_the_model_and_are_kept()
    {
        await using var app = await OpenWithToyAsync(site);
        var (page, again) = (app.Page, app.Page.Locator("#again"));
        async Task<string> AgainAsync()
        {
            await again.ClickAsync();
            await Assertions.Expect(again).ToHaveCountAsync(0);
            await Assertions.Expect(again).ToBeVisibleAsync(Slow);
            return await page.Locator(".message.assistant .prose").InnerTextAsync();
        }
        await page.Locator("#chat-settings-button").ClickAsync();
        await Assertions.Expect(page.Locator("#chat-defaults")).ToBeDisabledAsync();
        await page.Locator("#temperature").FillAsync("0");
        await Assertions.Expect(page.Locator("#chat-settings")).ToContainTextAsync("always the likeliest (0)");
        await app.ShotAsync("chat-settings");
        await AskAsync(app, "Tell me about a dog");
        await page.Locator("#agree").ClickAsync();
        await Assertions.Expect(again).ToBeVisibleAsync(Slow);
        var plain = await page.Locator(".message.assistant .prose").InnerTextAsync();
        Assert.Equal(plain, await AgainAsync());

        await page.Locator("#instructions").FillAsync("The dog is called Max. Max likes the sea.");
        var instructed = await AgainAsync();
        Assert.NotEqual(plain, instructed);
        await page.ReloadAsync();
        await page.Locator(".chats a", new() { HasText = "Tell me about a dog" }).ClickAsync();
        Assert.Equal(instructed, await AgainAsync());
        await page.Locator("#chat-settings-button").ClickAsync();
        await Assertions.Expect(page.Locator("#instructions")).ToHaveValueAsync("The dog is called Max. Max likes the sea.");
        await Assertions.Expect(page.Locator("#temperature")).ToHaveValueAsync("0");

        await page.Locator("#instructions").FillAsync("");
        await page.Locator("#longest-answer").SelectOptionAsync("512"); // the toy's own limit is 120
        var longer = await AgainAsync();
        Assert.True(longer.Length > plain.Length * 2 && longer.StartsWith(plain[..^5], StringComparison.Ordinal), $"Not a longer version of the same answer: {plain} --- {longer}");
        await page.Locator("#chat-defaults").ClickAsync();
        await Assertions.Expect(page.Locator("#temperature")).ToHaveValueAsync("0.7");
        await Assertions.Expect(page.Locator("#longest-answer")).ToHaveValueAsync("0");
        Assert.NotEqual(plain, await AgainAsync());
        app.AssertClean();
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{\"temperature\":99,\"topP\":-1,\"longestAnswer\":-5,\"instructions\":null}")]
    public async Task Damaged_chat_settings_do_not_stop_the_chat(string saved)
    {
        await using var app = await AppRig.OpenAsync(site, "", ColorScheme.Light, 390, 780, true);
        await app.Page.EvaluateAsync("saved => localStorage.setItem('brainspawn.chat.settings', saved)", saved);
        await app.Page.ReloadAsync();
        await app.Page.Locator("#chat-settings-button").ClickAsync();
        await Assertions.Expect(app.Page.Locator("#temperature")).ToHaveValueAsync(saved[0] == '{' ? "1.5" : "0.7"); // the slider ends there
        await Assertions.Expect(app.Page.Locator("#instructions")).ToHaveValueAsync("");
        await app.Page.Locator("#temperature").FillAsync("1");
        await app.Page.Locator("#chat-settings summary").ClickAsync();
        await app.ShotAsync("chat-settings-phone");
        await app.Page.Locator("#chat-defaults").ClickAsync();
        await app.Page.Locator("#chat-settings").GetByRole(AriaRole.Button, new() { Name = "Close the chat settings" }).ClickAsync();
        await Assertions.Expect(app.Page.Locator("#chat-settings")).ToHaveCountAsync(0);
        Assert.Null(await app.Page.EvaluateAsync<string?>("localStorage.getItem('brainspawn.chat.settings')"));
        app.AssertClean();
    }

    [Fact]
    public async Task A_model_is_listed_as_here_after_use_and_can_be_deleted()
    {
        await using var app = await OpenWithToyAsync(site);
        await AskAsync(app, "Hello");
        await app.Page.Locator("#agree").ClickAsync();
        await Assertions.Expect(app.Page.Locator("#again")).ToBeVisibleAsync(Slow);
        await app.Page.Locator(".sidebar .item[href='#/models']").ClickAsync();
        var row = app.Page.Locator($"[data-model='{Toy}']");
        await Assertions.Expect(row).ToHaveAttributeAsync("data-here", "yes");
        await Assertions.Expect(app.Page.Locator("[data-model='qwen3:4b-q4_k_m']")).ToHaveAttributeAsync("data-here", "no");
        await app.ShotAsync("models");
        await row.GetByRole(AriaRole.Button, new() { Name = "Delete Story toy from this device" }).ClickAsync();
        await Assertions.Expect(row).ToHaveAttributeAsync("data-here", "no");
        await app.Page.ReloadAsync();
        await Assertions.Expect(row).ToBeVisibleAsync(new() { Timeout = 30_000 });
        await Assertions.Expect(row).ToHaveAttributeAsync("data-here", "no");
        app.AssertClean();
    }

    [Fact]
    public async Task A_model_that_does_not_fit_on_the_disk_is_not_offered_for_download()
    {
        await using var app = await AppRig.OpenAsync(site);
        await app.GiveRoomAsync(200_000_000);
        await app.Page.Locator("#model").SelectOptionAsync("qwen3:0.6b-q8_0");
        await AskAsync(app, "Hello");
        await Assertions.Expect(app.Page.Locator("#consent")).ToContainTextAsync("Qwen3 0.6B needs 639 MB, and there is not that much left");
        await Assertions.Expect(app.Page.Locator("#agree")).ToHaveCountAsync(0);
        await app.ShotAsync("chat-no-room");
        await app.Page.Locator("#model").SelectOptionAsync(Toy);
        await app.Page.Locator("#send").ClickAsync();
        await Assertions.Expect(app.Page.Locator("#consent")).ToContainTextAsync("Download Story toy (1 MB)?"); // this one fits
        await Assertions.Expect(app.Page.Locator("#agree")).ToBeVisibleAsync();
        app.AssertClean();
    }

    [Fact]
    public async Task A_disk_that_fills_up_during_a_download_is_explained_and_can_be_tried_again()
    {
        await using var app = await OpenWithToyAsync(site);
        await AskAsync(app, "Tell me about a dog");
        await Assertions.Expect(app.Page.Locator("#agree")).ToBeVisibleAsync();
        await app.GiveRoomAsync(300_000);
        await app.Page.Locator("#agree").ClickAsync();
        await Assertions.Expect(app.Page.Locator("#chat-error")).ToContainTextAsync("Story toy needs 1 MB, and there is not that much left", new() { Timeout = 60_000 });
        await app.ShotAsync("chat-disk-full");
        await app.GiveRoomAsync(500_000_000);
        await app.Page.Locator("#chat-error button").ClickAsync();
        await Assertions.Expect(app.Page.Locator("#again")).ToBeVisibleAsync(Slow);
        await Assertions.Expect(app.Page.Locator("#chat-error")).ToHaveCountAsync(0);
    }

    [Fact]
    public async Task Without_webgpu_the_chat_says_so_and_offers_no_download()
    {
        await using var app = await AppRig.OpenAsync(site);
        await app.Context.AddInitScriptAsync("Object.defineProperty(Navigator.prototype, 'gpu', { get: () => undefined });");
        await app.Page.ReloadAsync();
        await Assertions.Expect(app.Page.Locator("#cannot-chat")).ToContainTextAsync("WebGPU");
        await AskAsync(app, "Hello");
        await Assertions.Expect(app.Page.Locator("#send")).ToBeDisabledAsync();
        await Assertions.Expect(app.Page.Locator("#consent")).ToHaveCountAsync(0);
        await app.ShotAsync("chat-no-gpu");
        app.AssertClean();
    }

    /// <summary>The device's own answers are replaced, because one machine cannot be all of these. The choice made from them is the real one.</summary>
    [Theory]
    [InlineData("Windows NT 10.0; Win64; x64", 32, 4e9, "qwen3:1.7b-q8_0")]
    [InlineData("Windows NT 10.0; Win64; x64", 32, 4e9, "qwen3:0.6b-q8_0", 900)] // too full for the larger one
    [InlineData("Windows NT 10.0; Win64; x64", 8, 4e9, "qwen3:0.6b-q8_0")]
    [InlineData("Windows NT 10.0; Win64; x64", 32, 1e9, "qwen3:0.6b-q8_0")]
    [InlineData("Linux; Android 16; K", 16, 4e9, "qwen3:0.6b-q8_0")]
    public async Task The_first_model_fits_the_device_and_a_choice_is_kept(string system, int memory, double buffer, string expected, int roomMB = 4000)
    {
        await using var app = BrowserStack.Wanted ? await AppRig.OpenAsync(site) : await AppRig.OpenOnDiskAsync(site);
        await app.GiveRoomAsync(roomMB * 1_000_000L);
        await app.Context.AddInitScriptAsync($$"""
            Object.defineProperty(Navigator.prototype, 'userAgent', { get: () => 'Mozilla/5.0 ({{system}})' });
            Object.defineProperty(Navigator.prototype, 'deviceMemory', { get: () => {{memory}} });
            Object.defineProperty(GPUSupportedLimits.prototype, 'maxBufferSize', { get: () => {{buffer:0}} });
            """);
        await app.Page.ReloadAsync();
        var model = app.Page.Locator("#model");
        await Assertions.Expect(app.Page.Locator(".chat")).ToHaveAttributeAsync("data-looked", "yes", new() { Timeout = 20_000 });
        await Assertions.Expect(model).ToHaveValueAsync(expected);
        await model.SelectOptionAsync(Toy);
        await app.Page.ReloadAsync();
        await Assertions.Expect(app.Page.Locator(".chat")).ToHaveAttributeAsync("data-looked", "yes", new() { Timeout = 20_000 });
        await Assertions.Expect(model).ToHaveValueAsync(Toy);
        app.AssertClean();
    }

    [Fact]
    public async Task What_a_model_writes_cannot_run_or_load_anything()
    {
        await using var app = await AppRig.OpenAsync(site);
        // A saved chat with an answer as bad as a model could be talked into, put where the app keeps its chats.
        await app.Page.EvaluateAsync("""
            async () => {
                const text = '# Title\n\n<script>window.hacked = 1</script><img src=x onerror="window.hacked = 2">\n\n[run](javascript:window.hacked=3) [data](data:text/html,x) [site](https://example.org/a)\n\n![pic](https://tracker.example/p.png?said=secret)\n\n<https://example.org/b> <javascript:window.hacked=4>\n\n| a | b |\n|---|---|\n| 1 | 2 |\n\n```\n<b>code</b>\n```\n\n[ref]\n\n[ref]: javascript:window.hacked=5';
                const chats = await (await navigator.storage.getDirectory()).getDirectoryHandle('chats', { create: true });
                const file = await (await chats.getFileHandle('bad.json', { create: true })).createWritable();
                await file.write(JSON.stringify({ id: 'bad', title: 'Bad answer', updated: '2026-01-01T00:00:00Z', messages: [{ role: 'user', text: '<b>hi</b>' }, { role: 'assistant', text }] }));
                await file.close();
            }
            """);
        var asked = new List<string>();
        app.Context.Request += (_, r) => { if (r.Url.Contains("example")) asked.Add(r.Url); };
        await app.Page.ReloadAsync();
        await app.Page.Locator(".chats a", new() { HasText = "Bad answer" }).ClickAsync();
        var prose = app.Page.Locator(".message.assistant .prose");
        await Assertions.Expect(prose.Locator("h1")).ToHaveTextAsync("Title");
        await Assertions.Expect(prose.Locator("table td")).ToHaveCountAsync(2);
        await Assertions.Expect(prose.Locator("pre code")).ToHaveTextAsync("<b>code</b>\n");
        await Assertions.Expect(app.Page.Locator(".bubble")).ToHaveTextAsync("<b>hi</b>");
        Assert.Equal(0, await prose.Locator("script, img, iframe, b").CountAsync());
        var links = await prose.Locator("a").EvaluateAllAsync<string[]>("all => all.map(a => (a.getAttribute('href') ?? '') + ' ' + a.target)");
        Assert.All(links, l => Assert.Matches("^(https://\\S+ _blank| ?_?b?l?a?n?k?)$", l));
        Assert.Contains("https://example.org/a _blank", links);
        await Task.Delay(500);
        Assert.Empty(asked);
        Assert.True(await app.Page.EvaluateAsync<bool>("window.hacked === undefined"));
        await app.ShotAsync("chat-hostile");
        app.AssertClean();
    }
}
