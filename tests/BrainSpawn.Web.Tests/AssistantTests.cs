using Microsoft.Playwright;

namespace BrainSpawn.Web.Tests;

/// <summary>Assistants: named, with instructions and a model of their own.</summary>
public class AssistantTests(Site site) : IClassFixture<Site>
{
    const string Toy = "tinystories:260k";
    static readonly LocatorAssertionsToBeVisibleOptions Slow = new() { Timeout = 180_000 };

    static Task<AppRig> OpenAsync(Site site, bool phone = false) => AppRig.OpenAsync(site, "", phone ? ColorScheme.Light : ColorScheme.Dark, phone ? 360 : 1280, phone ? 740 : 860, phone);
    static Task GoAsync(IPage page, string hash) => page.EvaluateAsync("hash => location.hash = hash", hash);
    static ILocator Card(IPage page, string name) => page.Locator($"[data-assistant='{name}']");

    static async Task AskAsync(IPage page, string text)
    {
        await page.Locator("#composer").FillAsync(text);
        await page.Locator("#composer").PressAsync("Enter");
    }

    static async Task<string> AnswerAsync(IPage page)
    {
        await Assertions.Expect(page.Locator("#again")).ToBeVisibleAsync(Slow);
        return await page.Locator(".message.assistant .prose").Last.InnerTextAsync();
    }

    [Fact]
    public async Task One_is_made_from_an_idea_changed_and_deleted()
    {
        await using var app = await OpenAsync(site);
        var page = app.Page;
        var (name, save) = (page.Locator("#assistant-name"), page.Locator("#assistant-save"));
        await page.Locator(".sidebar nav a", new() { HasText = "Assistants" }).ClickAsync();
        await Assertions.Expect(page.Locator("#assistants")).ToHaveAttributeAsync("data-looked", "yes");
        await Assertions.Expect(page.Locator(".person")).ToHaveCountAsync(0);
        await page.Locator("#ideas a", new() { HasText = "Explainer" }).ClickAsync();
        await Assertions.Expect(name).ToHaveValueAsync("Explainer");
        await Assertions.Expect(page.Locator("#instructions")).ToHaveValueAsync(new System.Text.RegularExpressions.Regex("^You explain things"));
        await app.ShotAsync("assistant-new");
        await name.FillAsync(" ");
        await Assertions.Expect(save).ToBeDisabledAsync();
        await name.FillAsync("Émile <i>");
        await page.Locator(".colors label").Nth(4).ClickAsync();
        await save.ClickAsync();
        await Assertions.Expect(Card(page, "Émile <i>")).ToContainTextAsync("Explains things in simple terms.");
        await Assertions.Expect(Card(page, "Émile <i>").Locator(".avatar.c4")).ToHaveTextAsync("É");

        await app.ReloadAsync();
        await page.Locator("#new-assistant").ClickAsync();
        await Assertions.Expect(name).ToHaveValueAsync("");
        await name.FillAsync("Ada");
        await save.ClickAsync();
        await Assertions.Expect(page.Locator(".person strong")).ToHaveTextAsync(["Ada", "Émile <i>"]);
        await app.ShotAsync("assistants");

        await page.GetByRole(AriaRole.Link, new() { Name = "Edit Ada" }).ClickAsync();
        await page.Locator("#assistant-about").FillAsync("Counts things");
        await page.Locator("#assistant-think").CheckAsync();
        await name.PressAsync("Enter");
        await Assertions.Expect(Card(page, "Ada")).ToContainTextAsync("Counts things");
        await page.GetByRole(AriaRole.Link, new() { Name = "Edit Ada" }).ClickAsync();
        await Assertions.Expect(page.Locator("#assistant-think")).ToBeCheckedAsync();
        await page.GoBackAsync(); // the address leads back, as on every page
        await Assertions.Expect(page.Locator(".person")).ToHaveCountAsync(2);
        await page.GoForwardAsync();
        await page.Locator("#assistant-delete").ClickAsync();
        await Assertions.Expect(page.Locator("#delete-agree")).ToBeInViewportAsync(new() { Ratio = 1 }); // where the user is looking
        await app.ShotAsync("assistant-delete");
        await page.Locator("#delete-agree").ClickAsync();
        await Assertions.Expect(page.Locator(".person strong")).ToHaveTextAsync(["Émile <i>"]);
        await app.ReloadAsync();
        await Assertions.Expect(page.Locator(".person strong")).ToHaveTextAsync(["Émile <i>"]);
        await GoAsync(page, "#/assistants/nobody");
        await Assertions.Expect(page.Locator("#assistant")).ToContainTextAsync("This assistant isn't on this device");
        app.AssertClean();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task It_is_given_tools_and_a_model_that_never_learned_them_goes_without(bool phone)
    {
        await using var app = await OpenAsync(site, phone);
        var page = app.Page;
        var (calculator, permission) = (page.Locator("#assistant-tools input[value=calculate]"), page.Locator("#assistant-permission"));
        await GoAsync(page, "#/assistants/new");
        await page.Locator("#assistant-name").FillAsync("Cal");
        await page.Locator("#assistant-model").SelectOptionAsync(Toy);
        await Assertions.Expect(page.Locator("#assistant-tools .tick")).ToHaveTextAsync(["ClockTells the date, the day of the week and the time now.", "CalculatorCalculates exactly.", "Draw a pictureDraws a picture and shows it to the user.", "Ask you a questionAsks the user one question, with answers to choose from.", "Run codeRuns a small JavaScript program and returns what it prints. The program can't reach files, the internet or this app.", "WikipediaLooks something up in Wikipedia. What it looks for is sent to wikipedia.org.", "Web searchSearches the internet. What it looks for is sent to the search service you chose on the Tools page."]);
        await Assertions.Expect(permission).ToHaveCountAsync(0); // nothing to ask about
        await calculator.CheckAsync();
        await Assertions.Expect(permission).ToHaveValueAsync("AskWhenRisky");
        await permission.SelectOptionAsync("AlwaysAsk");
        await Assertions.Expect(page.Locator("#no-tools")).ToContainTextAsync("Story toy can't use tools");
        await page.Locator("#assistant-tools").ScrollIntoViewIfNeededAsync();
        await app.ShotAsync("assistant-tools" + (phone ? "-phone" : ""));
        await page.Locator("#assistant-save").ClickAsync();
        await Assertions.Expect(Card(page, "Cal")).ToBeVisibleAsync();

        // A tool that another version of the app had, or a server that is gone: it is shown, and can be taken away.
        await page.EvaluateAsync("""
            async () => {
                const folder = await (await navigator.storage.getDirectory()).getDirectoryHandle('assistants');
                for await (const file of folder.values()) {
                    const read = JSON.parse(await (await file.getFile()).text());
                    read.tools.push('elsewhere_search');
                    const write = await file.createWritable();
                    await write.write(JSON.stringify(read));
                    await write.close();
                }
            }
            """);
        await app.ReloadAsync();
        await page.GetByRole(AriaRole.Link, new() { Name = "Edit Cal" }).ClickAsync();
        await Assertions.Expect(calculator).ToBeCheckedAsync();
        await Assertions.Expect(permission).ToHaveValueAsync("AlwaysAsk");
        var gone = page.Locator("#assistant-tools .tick", new() { HasText = "elsewhere_search" });
        await Assertions.Expect(gone).ToContainTextAsync("Unavailable");
        await gone.ClickAsync();
        await Assertions.Expect(gone).ToHaveCountAsync(0);
        await page.Locator("#assistant-save").ClickAsync();

        await page.GetByRole(AriaRole.Button, new() { Name = "Chat with Cal" }).ClickAsync();
        await Assertions.Expect(page.Locator("#tools-off")).ToHaveTextAsync("Story toy can't use tools. Cal answers without them.");
        await AskAsync(page, "What is 2 + 2?");
        await page.Locator("#agree").ClickAsync();
        await page.StopAsync(10);
        await AnswerAsync(page);
        await app.ShotAsync("assistant-tools-off" + (phone ? "-phone" : ""));
        await Assertions.Expect(page.Locator(".step")).ToHaveCountAsync(0);
        app.AssertClean();
    }

    [Fact]
    public async Task It_says_that_small_models_are_no_good_at_writing_code()
    {
        await using var app = await OpenAsync(site);
        var (page, note) = (app.Page, app.Page.Locator("#code-small"));
        await GoAsync(page, "#/assistants/new");
        await page.Locator("#assistant-model").SelectOptionAsync("qwen3:0.6b-q8_0");
        await page.Locator("#assistant-tools input[value=calculate]").CheckAsync();
        await Assertions.Expect(note).ToHaveCountAsync(0);
        await page.Locator("#assistant-tools input[value=run_code]").CheckAsync();
        await Assertions.Expect(note).ToContainTextAsync("Qwen3 0.6B is a small model.");
        await note.ScrollIntoViewIfNeededAsync();
        await app.ShotAsync("assistant-code");
        await page.Locator("#assistant-model").SelectOptionAsync("qwen3:1.7b-q8_0");
        await Assertions.Expect(note).ToHaveCountAsync(0);
        app.AssertClean();
    }

    /// <summary>The engine of the browser itself, with a model that knows tools: 639 MB to download, so only where a real chip is there to run it.</summary>
    [RealChipFact]
    public async Task It_uses_its_tool_in_the_browser()
    {
        await using var app = await AppRig.OpenOnDiskAsync(site);
        var page = app.Page;
        await GoAsync(page, "#/assistants/new");
        await page.Locator("#assistant-name").FillAsync("Cal");
        await page.Locator("#assistant-model").SelectOptionAsync("qwen3:0.6b-q8_0");
        await page.Locator("#assistant-tools input[value=calculate]").CheckAsync();
        await page.Locator("#assistant-permission").SelectOptionAsync("AlwaysAsk");
        await page.Locator("#assistant-save").ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Chat with Cal" }).ClickAsync();
        await AskAsync(page, "What is 1234 * 5678?");
        await page.Locator("#agree").ClickAsync();
        await page.Locator("#allow-always").ClickAsync(new() { Timeout = 900_000 });
        await Assertions.Expect(page.Locator(".step summary")).ToHaveTextAsync(new System.Text.RegularExpressions.Regex("^Used Calculator: .+ = 7006652$"), new() { Timeout = 180_000 });
        await Assertions.Expect(page.Locator("#again")).ToBeVisibleAsync(new() { Timeout = 180_000 });
        await Assertions.Expect(page.Locator(".message.assistant > .prose")).ToHaveTextAsync(new System.Text.RegularExpressions.Regex("7[, ]?006[, ]?652"));
        await app.ShotAsync("browser-tool-used");
        app.AssertClean();
    }

    /// <summary>The real Wikipedia is not asked: the test answers in its form.</summary>
    [RealChipFact]
    public async Task It_looks_something_up_in_wikipedia_and_shows_where()
    {
        await using var app = await AppRig.OpenOnDiskAsync(site);
        var (page, asked) = (app.Page, new List<string>());
        await page.Context.RouteAsync(new System.Text.RegularExpressions.Regex("^https://[a-z]+\\.wikipedia\\.org/"), route =>
        {
            lock (asked) asked.Add(route.Request.Url);
            return route.FulfillAsync(new()
            {
                ContentType = "application/json", Headers = new Dictionary<string, string> { ["access-control-allow-origin"] = "*" },
                Body = """{"batchcomplete":true,"query":{"pages":[{"pageid":1,"title":"Port Pelikan","index":1,"extract":"Port Pelikan is a village on an island. Its lighthouse was built in 1911 and is 37 metres tall.","fullurl":"https://en.wikipedia.org/wiki/Port_Pelikan"}]}}""",
            });
        });
        await GoAsync(page, "#/assistants/new");
        await page.Locator("#assistant-name").FillAsync("Wik");
        await page.Locator("#temperature").FillAsync("0");
        await page.Locator("#assistant-model").SelectOptionAsync("qwen3:0.6b-q8_0");
        await page.Locator("#assistant-tools input[value=wikipedia]").CheckAsync();
        await page.Locator("#assistant-save").ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Chat with Wik" }).ClickAsync();
        await AskAsync(page, "How tall is the lighthouse of Port Pelikan?");
        await page.Locator("#agree").ClickAsync();
        await page.Locator("#allow-always").WaitForAsync(new() { Timeout = 900_000 });
        lock (asked) Assert.Empty(asked); // nothing is sent before the user agrees
        await app.ShotAsync("wikipedia-asks");
        await page.Locator("#allow-always").ClickAsync();
        await Assertions.Expect(page.Locator("#again")).ToBeVisibleAsync(new() { Timeout = 180_000 });
        await Assertions.Expect(page.Locator(".sources a").First).ToHaveAttributeAsync("href", "https://en.wikipedia.org/wiki/Port_Pelikan");
        await Assertions.Expect(page.Locator(".message.assistant > .prose")).ToContainTextAsync("37");
        await app.ShotAsync("wikipedia-used");
        app.AssertClean();
    }

    /// <summary>A step may come from another device or out of a backup. What is no address of the web is no link.</summary>
    [Fact]
    public async Task Only_addresses_of_the_web_are_links()
    {
        await using var app = await OpenAsync(site);
        await app.Page.EvaluateAsync("""
            async () => {
                const folder = await (await navigator.storage.getDirectory()).getDirectoryHandle('chats', { create: true });
                const file = await (await folder.getFileHandle('a'.repeat(32) + '.json', { create: true })).createWritable();
                const sources = [{ title: 'Good', address: 'https://en.wikipedia.org/wiki/Good' }, { title: 'Bad', address: 'javascript:alert(1)' }, { title: 'Worse', address: 'file:///c:/secret' }];
                await file.write(JSON.stringify({ id: 'a'.repeat(32), title: 'Hello', updated: '2026-12-20T10:00:00Z', messages: [{ role: 'user', text: 'Hello' }, { role: 'assistant', text: 'Hello!', steps: [{ tool: 'wikipedia', title: 'Wikipedia', arguments: '{"query":"x"}', result: 'From Wikipedia.', sources }] }] }));
                await file.close();
            }
            """);
        await app.ReloadAsync();
        await app.Page.Locator(".chats a").ClickAsync();
        await Assertions.Expect(app.Page.Locator(".sources a")).ToHaveTextAsync(["Good"]);
        await Assertions.Expect(app.Page.Locator(".sources a")).ToHaveAttributeAsync("rel", "noopener noreferrer");
        await app.ShotAsync("wikipedia-sources");
        app.AssertClean();
    }

    /// <summary>With a real model. At temperature 0 the same words in give the same words out, so the answers show what the model was told.</summary>
    [Fact]
    public async Task It_answers_with_its_own_instructions_and_model()
    {
        await using var app = await OpenAsync(site);
        var page = app.Page;
        const string Question = "Tell me about a dog", Instructions = "The dog is called Max. Max likes the sea.";
        await Assertions.Expect(page.Locator(".chat")).ToHaveAttributeAsync("data-looked", "yes", new() { Timeout = 20_000 });
        var mine = await page.Locator("#model").InputValueAsync();
        Assert.NotEqual(Toy, mine);

        await GoAsync(page, "#/assistants/new");
        await page.Locator("#assistant-name").FillAsync("Dot");
        await page.Locator("#assistant-about").FillAsync("Knows dogs");
        await page.Locator("#instructions").FillAsync(Instructions);
        await page.Locator("#temperature").FillAsync("0");
        await page.Locator("#assistant-model").SelectOptionAsync(Toy);
        await page.Locator("#assistant-save").ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Chat with Dot" }).ClickAsync();
        await Assertions.Expect(page.Locator(".welcome")).ToContainTextAsync("Knows dogs");
        await Assertions.Expect(page.Locator(".topbar-title")).ToHaveTextAsync("Dot");
        await Assertions.Expect(page.Locator("#model")).ToHaveValueAsync(Toy);
        await app.ShotAsync("assistant-chat-empty");
        await AskAsync(page, Question);
        await page.Locator("#agree").ClickAsync();
        var told = await AnswerAsync(page);
        await app.ShotAsync("assistant-chat");

        // The next chat is one with a model again, the chosen one. Told the same, it says the same; told nothing, something else.
        await page.Locator(".sidebar nav a", new() { HasText = "New chat" }).ClickAsync();
        await Assertions.Expect(page.Locator(".topbar-title")).ToHaveTextAsync("BrainSpawn");
        await Assertions.Expect(page.Locator("#model")).ToHaveValueAsync(mine);
        await page.Locator("#model").SelectOptionAsync(Toy);
        await page.Locator("#chat-settings-button").ClickAsync();
        await page.Locator("#temperature").FillAsync("0");
        await AskAsync(page, Question);
        Assert.NotEqual(told, await AnswerAsync(page));
        await page.Locator("#instructions").FillAsync("Your name is Dot.\n\n" + Instructions);
        await page.Locator("#again").ClickAsync();
        await Assertions.Expect(page.Locator(".versions")).ToHaveTextAsync("2 / 2", new() { Timeout = 180_000 });
        Assert.Equal(told, await AnswerAsync(page));

        // After a restart the first chat is still one with Dot.
        await app.ReloadAsync();
        var saved = page.Locator(".chats .item", new() { Has = page.Locator(".avatar") });
        await saved.Locator("a").ClickAsync();
        await Assertions.Expect(page.Locator(".topbar-title")).ToHaveTextAsync("Dot");
        await AskAsync(page, "And a cat");
        await Assertions.Expect(page.Locator(".message.assistant")).ToHaveCountAsync(2, new() { Timeout = 180_000 });
        await AnswerAsync(page);

        // Without Dot the chat is still there.
        await page.Locator("#assistant-button").ClickAsync();
        await page.Locator("#assistant-delete").ClickAsync();
        await page.Locator("#delete-agree").ClickAsync();
        await page.Locator(".chats a", new() { HasText = Question }).Last.ClickAsync();
        await Assertions.Expect(page.Locator("#chat-settings-button")).ToBeVisibleAsync();
        await Assertions.Expect(page.Locator(".avatar")).ToHaveCountAsync(0);
        app.AssertClean();
    }

    [Fact]
    public async Task Search_finds_it_and_a_phone_has_room_for_it()
    {
        await using var app = await OpenAsync(site, phone: true);
        var page = app.Page;
        async Task FitsAsync() => Assert.True(await page.EvaluateAsync<bool>("document.querySelector('main').scrollWidth <= innerWidth"), "The page scrolls sideways.");
        await GoAsync(page, "#/assistants/new/language");
        await page.Locator("#assistant-name").FillAsync("Donaudampfschifffahrtsgesellschaftskapit"); // forty letters without a gap
        await app.ShotAsync("assistant-new-phone");
        await FitsAsync();
        await page.Locator("#assistant-save").ClickAsync();
        await Assertions.Expect(page.Locator(".person")).ToHaveCountAsync(1);
        Assert.Equal(0, await page.EvaluateAsync<int>("document.querySelector('main').scrollTop"));
        await app.ShotAsync("assistants-phone");
        await FitsAsync();
        await page.Locator(".topbar .only-small").ClickAsync();
        await page.Locator("#search-open").ClickAsync();
        await page.Locator("#palette-box").FillAsync("chat donau");
        await page.Locator("#palette [role=option]").ClickAsync();
        await Assertions.Expect(page.Locator(".welcome h1")).ToHaveTextAsync("Donaudampfschifffahrtsgesellschaftskapit");
        await app.ShotAsync("assistant-chat-phone");
        Assert.True(await page.EvaluateAsync<bool>("() => { const name = document.querySelector('.welcome h1').getBoundingClientRect(); return name.left >= 0 && name.right <= innerWidth; }"), "The name is wider than the phone.");
        await FitsAsync();
        app.AssertClean();
    }
}
