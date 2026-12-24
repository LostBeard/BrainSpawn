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

    [Fact]
    public async Task The_same_question_can_be_asked_twice()
    {
        await using var app = await OpenWithToyAsync(site);
        var (questions, answers) = (app.Page.Locator(".message.user"), app.Page.Locator(".under"));
        for (var time = 1; time <= 2; time++)
        {
            await AskAsync(app, "Hello");
            if (time == 1) await app.Page.Locator("#agree").ClickAsync();
            await Assertions.Expect(app.Page.Locator(".writing")).ToBeVisibleAsync(Slow);
            await app.Page.Locator("#stop").ClickAsync();
            await Assertions.Expect(questions).ToHaveCountAsync(time);
            await Assertions.Expect(answers).ToHaveCountAsync(time, new() { Timeout = 15_000 });
        }
        app.AssertClean();
    }

    /// <summary>A second answer may come from another model. That one is not here yet, and up to gigabytes.</summary>
    [Fact]
    public async Task Answering_again_with_another_model_asks_before_it_downloads()
    {
        await using var app = await OpenWithToyAsync(site);
        await AskAsync(app, "Hello");
        await app.Page.Locator("#agree").ClickAsync();
        await Assertions.Expect(app.Page.Locator(".writing")).ToBeVisibleAsync(Slow);
        await app.Page.Locator("#stop").ClickAsync();
        await app.Page.Locator("#again").WaitForAsync();
        await app.Page.Locator("#model").SelectOptionAsync("qwen3:0.6b-q8_0");
        await app.Page.Locator("#again").ClickAsync();
        await Assertions.Expect(app.Page.Locator("#consent")).ToContainTextAsync("Qwen3 0.6B");
        await Assertions.Expect(app.Page.Locator("#activity")).ToHaveCountAsync(0);
        await Assertions.Expect(app.Page.Locator(".message.assistant")).ToHaveCountAsync(1); // the first answer is still there

        // Back to the model that is here: it answers at once.
        await app.Page.Locator("#model").SelectOptionAsync(Toy);
        await Assertions.Expect(app.Page.Locator("#consent")).ToHaveCountAsync(0);
        await app.Page.Locator("#again").ClickAsync();
        await Assertions.Expect(app.Page.Locator(".writing")).ToBeVisibleAsync(Slow);
        await app.Page.Locator("#stop").ClickAsync();
        app.AssertClean();
    }

    [Fact]
    public async Task Leaving_or_deleting_a_chat_while_it_is_answered_leaves_nothing_behind()
    {
        await using var app = await OpenWithToyAsync(site);
        var (page, writing, chats) = (app.Page, app.Page.Locator(".writing"), app.Page.Locator(".chats a"));
        await AskAsync(app, "Tell me about a dog");
        await page.Locator("#agree").ClickAsync();
        await Assertions.Expect(writing).ToBeVisibleAsync(Slow);
        await page.Locator(".sidebar .item[href='#/']").First.ClickAsync(); // New chat
        await Assertions.Expect(chats).ToHaveCountAsync(1, new() { Timeout = 15_000 }); // the answer has ended, and is saved with its chat
        await Task.Delay(500);
        await Assertions.Expect(page.Locator(".message")).ToHaveCountAsync(0);

        await chats.ClickAsync();
        await AskAsync(app, "And a cat");
        await Assertions.Expect(writing).ToBeVisibleAsync(Slow);
        await page.Locator(".chats .item").HoverAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Delete the chat Tell me about a dog" }).ClickAsync();
        await Assertions.Expect(page.Locator("#stop")).ToHaveCountAsync(0, new() { Timeout = 15_000 });
        await Task.Delay(1000); // time to save what should be gone
        await Assertions.Expect(chats).ToHaveCountAsync(0);
        await Assertions.Expect(page.Locator(".message")).ToHaveCountAsync(0);
        await page.ReloadAsync();
        await page.Locator("[data-looked=yes]").WaitForAsync();
        await Assertions.Expect(chats).ToHaveCountAsync(0);
        app.AssertClean();
    }

    /// <summary>An answer takes a moment to end. Who comes back in that moment sees the chat with it, and not what was saved before.</summary>
    [Fact]
    public async Task Coming_back_to_a_chat_whose_answer_is_still_ending_loses_nothing()
    {
        await using var app = await OpenWithToyAsync(site);
        var (page, writing, answers) = (app.Page, app.Page.Locator(".writing"), app.Page.Locator(".message.assistant:not(.writing)"));
        await AskAsync(app, "Tell me about a dog");
        await page.Locator("#agree").ClickAsync();
        await Assertions.Expect(writing).ToBeVisibleAsync(Slow);
        await page.Locator("#stop").ClickAsync();
        await Assertions.Expect(answers).ToHaveCountAsync(1, new() { Timeout = 15_000 });
        await AskAsync(app, "And a cat");
        await Assertions.Expect(writing).ToBeVisibleAsync(Slow);
        await page.EvaluateAsync("() => { document.querySelector(\".sidebar .item[href='#/']\").click(); document.querySelector('.chats a').click(); }");
        await Assertions.Expect(answers).ToHaveCountAsync(2, new() { Timeout = 15_000 });
        await Assertions.Expect(page.Locator(".bubble")).ToHaveTextAsync(["Tell me about a dog", "And a cat"]);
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

    static async Task GiveRoomAsync(AppRig app, long bytes)
    {
        var browser = await app.Context.NewCDPSessionAsync(app.Page);
        await browser.SendAsync("Storage.overrideQuotaForOrigin", new() { ["origin"] = new Uri(app.Page.Url).GetLeftPart(UriPartial.Authority), ["quotaSize"] = bytes });
    }

    [Fact]
    public async Task A_model_that_does_not_fit_on_the_disk_is_not_offered_for_download()
    {
        await using var app = await AppRig.OpenAsync(site);
        await GiveRoomAsync(app, 200_000_000);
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
        await GiveRoomAsync(app, 300_000);
        await app.Page.Locator("#agree").ClickAsync();
        await Assertions.Expect(app.Page.Locator("#chat-error")).ToContainTextAsync("Story toy needs 1 MB, and there is not that much left", new() { Timeout = 60_000 });
        await app.ShotAsync("chat-disk-full");
        await GiveRoomAsync(app, 500_000_000);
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
        await GiveRoomAsync(app, roomMB * 1_000_000L);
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
