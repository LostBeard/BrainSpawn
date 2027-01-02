using System.Text.RegularExpressions;
using Microsoft.Playwright;

namespace BrainSpawn.Web.Tests;

/// <summary>Real chats with a real model: the 1 MB story toy, downloaded from Hugging Face, which even an emulated graphics chip can run.</summary>
public class ChatTests(Site site, Xunit.Abstractions.ITestOutputHelper output) : IClassFixture<Site>
{
    const string Toy = "tinystories:260k";
    static readonly LocatorAssertionsToBeVisibleOptions Slow = new() { Timeout = 180_000 };

    static async Task<AppRig> OpenWithToyAsync(Site site, ColorScheme scheme = ColorScheme.Dark, bool phone = false)
    {
        var app = await AppRig.OpenAsync(site, "", scheme, phone ? 390 : 1280, phone ? 780 : 860, phone);
        await app.Page.Locator("#model").SelectOptionAsync(Toy);
        return app;
    }

    /// <summary>Opens the page again with this in the address, and waits until the app says that it has read it. Before that, the old page is still there.</summary>
    static Task AskOfAddressAsync(AppRig app, string what) => app.Page.RunAndWaitForConsoleMessageAsync(() => app.Page.EvaluateAsync($"location.href = location.pathname + '?{what}'"), new() { Predicate = m => m.Text.StartsWith($"[brainspawn] ?{what}:"), Timeout = 60_000 });

    /// <summary>Links from social media add something to the address ("?utm_source=..."). With that in it, the first click in the menu loaded the whole app again.</summary>
    [Fact]
    public async Task What_a_link_adds_to_the_address_does_not_make_a_click_reload_the_page()
    {
        await using var app = await AppRig.OpenAsync(site);
        await app.Page.GotoAsync(site.Url + "?utm_source=a&fbclid=b#/models");
        await Assertions.Expect(app.Page.Locator(".sidebar .item[href='#/models']")).ToHaveAttributeAsync("aria-current", "page", new() { Timeout = 60_000 });
        await app.Page.EvaluateAsync("window.stillTheSame = true");
        foreach (var to in new[] { "#/", "#/models", "#/" })
        {
            await app.Page.Locator($".sidebar .item[href='{to}']").ClickAsync();
            await Assertions.Expect(app.Page).ToHaveURLAsync(new Uri(site.Url).GetLeftPart(UriPartial.Path) + to);
        }
        await app.Page.WaitForTimeoutAsync(500);
        Assert.True(await app.Page.EvaluateAsync<bool>("window.stillTheSame === true"), "A click has loaded the app again.");
        app.AssertClean();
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

        await app.ReloadAsync();
        await app.Page.Locator(".shell").WaitForAsync();
        if (phone) await app.Page.Locator(".topbar .only-small").ClickAsync();
        await app.Page.Locator(".chats a", new() { HasText = "Tell me about a dog" }).ClickAsync();
        await Assertions.Expect(app.Page.Locator(".bubble")).ToHaveTextAsync("Tell me about a dog");
        Assert.Equal(text, await answer.InnerTextAsync());
        await app.Page.Locator("#composer").FillAsync("And a cat"); // agreed once, so no second question
        await app.Page.Locator("#send").ClickAsync();
        await Assertions.Expect(app.Page.Locator(".message.assistant:not(.writing) .prose")).ToHaveCountAsync(2, new() { Timeout = 180_000 });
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
        await Assertions.Expect(app.Page.Locator("#again")).ToBeVisibleAsync(new() { Timeout = 240_000 });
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
        await app.Page.StopAsync();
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
        await Assertions.Expect(unanswered).ToContainTextAsync("You stopped it before it wrote anything.", new() { Timeout = 30_000 });
        await app.ShotAsync("chat-unanswered");

        await app.ReloadAsync();
        await app.Page.Locator(".chats a", new() { HasText = "Tell me about a dog" }).ClickAsync();
        await Assertions.Expect(unanswered).ToContainTextAsync("This question wasn't answered.");
        await unanswered.GetByRole(AriaRole.Button, new() { Name = "Try again" }).ClickAsync();
        await Assertions.Expect(unanswered).ToHaveCountAsync(0);
        await Assertions.Expect(app.Page.Locator("#again")).ToBeVisibleAsync(Slow);
        await Assertions.Expect(app.Page.Locator(".bubble")).ToHaveCountAsync(1);
        await Assertions.Expect(unanswered).ToHaveCountAsync(0);
        app.AssertClean();
    }

    /// <summary>A browser ends a page that needs too much memory and starts it again: on an iPhone, when the user changes to a second model.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_chat_opens_again_when_the_page_was_lost_before_the_answer(bool phone)
    {
        await using var app = await AppRig.OpenAsync(site, scheme: phone ? ColorScheme.Light : ColorScheme.Dark, width: phone ? 360 : 1280, height: phone ? 740 : 860, phone: phone);
        var (page, unanswered) = (app.Page, app.Page.Locator("#unanswered"));
        await page.Locator("#model").SelectOptionAsync("tinystories:260k", new() { Timeout = 60_000 });
        await AskAsync(app, "Tell me about a dog");
        await page.Locator("#agree").ClickAsync();
        await Assertions.Expect(page.Locator("#stop")).ToBeVisibleAsync();
        await Assertions.Expect(page.Locator(".chats a")).ToHaveCountAsync(1); // the question is stored
        await app.ReloadAsync(); // while it downloads and loads
        await Assertions.Expect(page.Locator(".bubble")).ToHaveTextAsync("Tell me about a dog");
        await Assertions.Expect(unanswered).ToContainTextAsync("BrainSpawn started again before this was answered.");
        await app.ShotAsync("chat-lost-" + (phone ? "phone" : "desktop"));
        await unanswered.GetByRole(AriaRole.Button, new() { Name = "Try again" }).ClickAsync();
        await Assertions.Expect(page.Locator("#again")).ToBeVisibleAsync(Slow);
        await Assertions.Expect(page.Locator(".bubble")).ToHaveCountAsync(1);

        await app.ReloadAsync(); // with the answer there, a new chat is what everybody expects
        await page.Locator("[data-looked=yes]").WaitForAsync();
        await Assertions.Expect(page.Locator(".message")).ToHaveCountAsync(0);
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
        await app.ReloadAsync();
        await Assertions.Expect(think).ToHaveAttributeAsync("aria-pressed", "true");
        await think.ClickAsync();
        await Assertions.Expect(think).ToHaveAttributeAsync("aria-pressed", "false");
        app.AssertClean();
    }

    [Fact]
    public async Task An_edited_question_and_a_second_answer_stand_beside_the_first_ones()
    {
        await using var app = await OpenWithToyAsync(site);
        var page = app.Page;
        var (question, answer, writing) = (page.Locator(".message.user"), page.Locator(".message.assistant:not(.writing)"), page.Locator(".writing"));
        async Task<string> StoppedAsync()
        {
            await page.StopAsync(30);
            await page.Locator("#again").WaitForAsync();
            return await answer.Locator(".prose").InnerTextAsync();
        }
        Task TurnAsync(ILocator message, string to) => message.GetByRole(AriaRole.Button, new() { Name = to + " version" }).ClickAsync();
        await AskAsync(app, "Tell me about a dog");
        await page.Locator("#agree").ClickAsync();
        var dog = await StoppedAsync();
        await Assertions.Expect(page.Locator(".versions")).ToHaveCountAsync(0);

        await question.HoverAsync();
        await question.GetByRole(AriaRole.Button, new() { Name = "Edit this message" }).ClickAsync();
        var box = page.Locator("#edit-box");
        await Assertions.Expect(box).ToBeFocusedAsync();
        await Assertions.Expect(box).ToHaveValueAsync("Tell me about a dog");
        await app.ShotAsync("chat-edit");
        await box.PressAsync("Escape");
        await Assertions.Expect(question.Locator(".bubble")).ToHaveTextAsync("Tell me about a dog");
        await question.HoverAsync();
        await question.GetByRole(AriaRole.Button, new() { Name = "Edit this message" }).ClickAsync();
        await box.FillAsync("Tell me about a cat");
        await box.PressAsync("Enter");
        await Assertions.Expect(question.Locator(".bubble")).ToHaveTextAsync("Tell me about a cat");
        var cat = await StoppedAsync();
        await Assertions.Expect(question.Locator(".versions")).ToHaveTextAsync(new Regex(@"^\s*2 / 2\s*$"));
        await page.Locator("#again").ClickAsync();
        var second = await StoppedAsync();
        await Assertions.Expect(answer.Locator(".versions")).ToHaveTextAsync(new Regex(@"^\s*2 / 2\s*$"));
        await app.ShotAsync("chat-versions");
        await TurnAsync(answer, "Earlier");
        await Assertions.Expect(answer.Locator(".prose")).ToHaveTextAsync(cat);
        await TurnAsync(question, "Earlier");
        await Assertions.Expect(question.Locator(".bubble")).ToHaveTextAsync("Tell me about a dog");
        await Assertions.Expect(answer.Locator(".prose")).ToHaveTextAsync(dog);
        await Assertions.Expect(answer.Locator(".versions")).ToHaveCountAsync(0);
        // It is shown before it is written. WaitForFunctionAsync does not wait for an async function, and beside the file lies the one the browser is still writing (.crswap).
        for (var tries = 0; !await page.EvaluateAsync<bool>("""
            async () => {
                const folder = await (await navigator.storage.getDirectory()).getDirectoryHandle('chats');
                for await (const file of folder.values()) if (file.name.endsWith('.json')) try { return JSON.parse(await (await file.getFile()).text()).last === 1; } catch { }
                return false;
            }
            """); tries++)
        {
            Assert.True(tries < 150, "The version that is shown was not written.");
            await Task.Delay(100);
        }

        await app.ReloadAsync();
        await page.Locator(".chats a").ClickAsync();
        await Assertions.Expect(question.Locator(".bubble")).ToHaveTextAsync("Tell me about a dog"); // the version that was shown
        await TurnAsync(question, "Later");
        await Assertions.Expect(question.Locator(".bubble")).ToHaveTextAsync("Tell me about a cat");
        await Assertions.Expect(answer.Locator(".prose")).ToHaveTextAsync(second); // the newest of what followed
        app.AssertClean();
    }

    /// <summary>The first answer is not lost when there is no second one.</summary>
    /// <summary>The question is about a download. A model that is here needs none, whoever put it here, and one whose file is gone needs it again.</summary>
    [Fact]
    public async Task Only_a_model_that_is_not_here_is_asked_about()
    {
        await using var app = await OpenWithToyAsync(site);
        var (page, consent, answers) = (app.Page, app.Page.Locator("#consent"), app.Page.Locator(".message.assistant:not(.writing)"));
        await AskAsync(app, "Hello");
        await page.Locator("#agree").ClickAsync();
        await page.StopAsync();
        await Assertions.Expect(answers).ToHaveCountAsync(1);

        Assert.Contains(Toy, await page.EvaluateAsync<string>("() => { const key = 'brainspawn.models.agreed', was = localStorage.getItem(key) ?? ''; localStorage.removeItem(key); return was; }"));
        await AskAsync(app, "And a cat");
        await page.StopAsync();
        await Assertions.Expect(answers).ToHaveCountAsync(2);
        await Assertions.Expect(consent).ToHaveCountAsync(0);

        await app.ReloadAsync(); // the worker lets go of the file
        await page.Locator("[data-looked=yes]").WaitForAsync(); // now the app believes that the model is here
        Assert.True(await page.EvaluateAsync<int>("""
            async () => {
                let gone = 0;
                const clean = async folder => {
                    const entries = [];
                    for await (const entry of folder.values()) entries.push(entry);
                    for (const entry of entries)
                        if (entry.kind === 'directory') await clean(entry);
                        else if (entry.name.includes('stories260K')) { await folder.removeEntry(entry.name); gone++; }
                };
                await clean(await navigator.storage.getDirectory());
                return gone;
            }
            """) > 0);
        await AskAsync(app, "And a fish");
        await Assertions.Expect(consent).ToContainTextAsync("Download Story toy (1 MB)?");
        app.AssertClean();
    }

    [Fact]
    public async Task An_answer_comes_back_when_another_is_stopped_before_its_first_word()
    {
        await using var app = await OpenWithToyAsync(site);
        await app.GiveRoomAsync(2_000_000_000);
        var page = app.Page;
        await AskAsync(app, "Hello");
        await page.Locator("#agree").ClickAsync();
        await page.StopAsync();
        await page.Locator("#again").WaitForAsync();
        var first = await page.Locator(".message.assistant .prose").InnerTextAsync();
        await page.Locator("#model").SelectOptionAsync("qwen3:0.6b-q8_0"); // its download leaves time to stop
        await page.Locator("#again").ClickAsync();
        await page.Locator("#agree").ClickAsync();
        await Assertions.Expect(page.Locator("#activity")).ToBeVisibleAsync();
        await Assertions.Expect(page.Locator(".message.assistant .prose")).ToHaveCountAsync(0);
        await page.Locator("#stop").ClickAsync();
        await Assertions.Expect(page.Locator("#unanswered")).ToContainTextAsync("You stopped it before it wrote anything.", new() { Timeout = 15_000 });
        await Assertions.Expect(page.Locator(".message.assistant .prose")).ToHaveTextAsync(first);
        app.AssertClean();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Questions_wait_for_their_turn(bool phone)
    {
        await using var app = await OpenWithToyAsync(site, phone ? ColorScheme.Light : ColorScheme.Dark, phone);
        await app.GiveRoomAsync(2_000_000_000);
        var (page, waiting, asked) = (app.Page, app.Page.Locator("#waiting li"), app.Page.Locator(".bubble"));
        await page.Locator("#model").SelectOptionAsync("qwen3:0.6b-q8_0"); // while it is downloaded there is time for all this
        await AskAsync(app, "Tell me about a dog");
        await page.Locator("#agree").ClickAsync();
        await Assertions.Expect(page.Locator("#activity")).ToBeVisibleAsync();
        await AskAsync(app, "And a cat");
        await AskAsync(app, "And a very long question about a bird that does not fit into one line of a phone, nor of a wide window when it goes on and on like this one does");
        await AskAsync(app, "And a fish");
        await Assertions.Expect(waiting).ToHaveCountAsync(3);
        await Assertions.Expect(asked).ToHaveCountAsync(1);
        await page.Locator("#composer").FillAsync("One more");
        await Assertions.Expect(page.Locator("#queue")).ToBeVisibleAsync();
        await app.ShotAsync($"chat-waiting-{(phone ? "phone" : "desktop")}");
        Assert.Equal(0, await page.EvaluateAsync<int>("document.documentElement.scrollWidth - document.documentElement.clientWidth"));
        await page.Locator("#composer").FillAsync("");
        await waiting.Nth(1).GetByRole(AriaRole.Button).ClickAsync();
        await Assertions.Expect(waiting).ToHaveTextAsync(["And a cat", "And a fish"]);

        await page.Locator("#stop").ClickAsync();
        await Assertions.Expect(page.Locator("#go-on")).ToBeVisibleAsync(new() { Timeout = 15_000 }); // who stops an answer does not want the next one at once
        await Assertions.Expect(asked).ToHaveCountAsync(1);
        await app.ReloadAsync();
        await page.Locator("[data-looked=yes]").WaitForAsync();
        if (phone) await page.Locator(".topbar .only-small").ClickAsync();
        await page.Locator(".chats a").ClickAsync();
        await Assertions.Expect(waiting).ToHaveTextAsync(["And a cat", "And a fish"]);
        await page.Locator("#model").SelectOptionAsync(Toy);
        await page.Locator("#go-on").ClickAsync();
        await Assertions.Expect(page.Locator("#consent")).ToContainTextAsync("Story toy");
        await page.Locator("#agree").ClickAsync();
        await Assertions.Expect(asked).ToHaveTextAsync(["Tell me about a dog", "And a cat", "And a fish"], new() { Timeout = 180_000 }); // the last one by itself, after the answer before it
        await Assertions.Expect(waiting).ToHaveCountAsync(0);
        await Assertions.Expect(page.Locator("#again")).ToBeVisibleAsync(Slow);
        await Assertions.Expect(page.Locator(".message.assistant .prose")).ToHaveCountAsync(2);
        app.AssertClean();
    }

    /// <summary>In a window as low as the app's own on a small screen, the chats ran into what stands below them.</summary>
    [Fact]
    public async Task Many_chats_leave_the_rest_of_the_sidebar_alone()
    {
        await using var app = await AppRig.OpenAsync(site, height: 651);
        var page = app.Page;
        await page.EvaluateAsync("""
            async () => {
                const folder = await (await navigator.storage.getDirectory()).getDirectoryHandle('chats', { create: true });
                for (let i = 0; i < 12; i++) {
                    const file = await (await folder.getFileHandle(`c${i}.json`, { create: true })).createWritable();
                    await file.write(JSON.stringify({ id: `c${i}`, title: `Chat ${i}`, updated: '2026-12-20T10:00:00Z', messages: [{ role: 'user', text: 'Hello' }] }));
                    await file.close();
                }
            }
            """);
        await app.ReloadAsync();
        await Assertions.Expect(page.Locator(".chats .item")).ToHaveCountAsync(12);
        await app.ShotAsync("sidebar-many-chats");
        var (chats, below) = (await page.Locator(".chats").BoundingBoxAsync(), await page.Locator(".sidebar .bottom").BoundingBoxAsync());
        Assert.True(chats!.Y + chats.Height <= below!.Y, $"The chats end at {chats.Y + chats.Height}, and what is below begins at {below.Y}.");
        Assert.True(await page.Locator(".chats").EvaluateAsync<bool>("e => getComputedStyle(e).overflowY === 'auto' && e.clientHeight >= 100 && e.scrollHeight > e.clientHeight")); // they are not drawn beyond it
        // All of the rest is in sight, with one thing that rolls and not two, and a name has the room that the hidden buttons do not need.
        Assert.Equal(0, await page.Locator(".sidebar").EvaluateAsync<int>("e => e.scrollHeight - e.clientHeight"));
        await Assertions.Expect(page.Locator(".sidebar .bottom a").Last).ToBeInViewportAsync(new() { Ratio = 1 });
        Assert.InRange((await page.Locator(".chats .item a").Nth(5).BoundingBoxAsync())!.Width, 180, 236);
        // A display's scale or the browser's zoom makes the window lower, so every height counts, and on a narrow one the same as a drawer.
        var wrong = new List<string>();
        foreach (var width in new[] { 1280, 390 })
        {
            await page.SetViewportSizeAsync(width, 651);
            if (width == 390) await page.Locator(".topbar .only-small").ClickAsync();
            for (var height = 1000; height >= 320; height -= 17)
            {
                await page.SetViewportSizeAsync(width, height);
                if (await page.EvaluateAsync<string>("""
                    () => {
                        const bar = document.querySelector('.sidebar'), parts = [...bar.children].filter(e => e.offsetHeight), said = [];
                        const box = e => e.getBoundingClientRect(), name = e => e.className || e.tagName;
                        parts.forEach((e, i) => {
                            if (i && box(e).top < box(parts[i - 1]).bottom - .5) said.push(name(e) + ' begins ' + Math.round(box(parts[i - 1]).bottom - box(e).top) + ' px inside ' + name(parts[i - 1]));
                            if (getComputedStyle(e).overflowY === 'visible' && e.scrollHeight > e.clientHeight + 1) said.push(name(e) + ' is drawn ' + (e.scrollHeight - e.clientHeight) + ' px beyond its end');
                        });
                        bar.scrollTop = 1e6;
                        const last = box([...bar.querySelectorAll('.bottom a')].pop());
                        if (last.bottom > innerHeight + .5) said.push('the last entry cannot be reached');
                        bar.scrollTop = 0;
                        return said.join(', ');
                    }
                    """) is { Length: > 0 } fault) wrong.Add($"{width} x {height}: {fault}");
            }
        }
        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
        await page.Keyboard.PressAsync("Escape");
        await page.SetViewportSizeAsync(1280, 651);

        await page.Locator(".chats .item").Last.ScrollIntoViewIfNeededAsync();
        await Assertions.Expect(page.Locator(".chats .item").Last).ToBeInViewportAsync();
        await page.Locator(".chats .item").Last.HoverAsync();
        await app.ShotAsync("sidebar-many-chats-hover");
        await page.Locator(".chats .item").Last.GetByTitle("Delete").ClickAsync();
        await Assertions.Expect(page.Locator(".chats .item")).ToHaveCountAsync(11);
        app.AssertClean();
    }

    /// <summary>For a moment a browser refuses to read a file that is being written.</summary>
    [Fact]
    public async Task Chats_are_all_there_while_another_tab_writes_them()
    {
        await using var app = await AppRig.OpenAsync(site);
        var other = await app.Context.NewPageAsync();
        await other.GotoAsync(new Uri(new Uri(app.Page.Url), "favicon.svg").ToString());
        await other.EvaluateAsync("""
            async () => {
                const folder = await (await navigator.storage.getDirectory()).getDirectoryHandle('chats', { create: true });
                const save = async i => {
                    const file = await (await folder.getFileHandle(`c${i}.json`, { create: true })).createWritable();
                    await file.write(JSON.stringify({ id: `c${i}`, title: `Chat ${i}`, updated: '2026-12-20T10:00:00Z', messages: [{ role: 'user', text: 'Hello' }] }));
                    await file.close();
                };
                for (let i = 0; i < 20; i++) await save(i);
                window.writes = 0;
                window.write = on => {
                    window.on = on;
                    if (on) for (let i = 0; i < 20; i++) (async () => { while (window.on) { await save(i); window.writes++; } })();
                };
            }
            """);
        // Only from its first words on: the start itself takes all that a small computer has.
        app.Page.Console += (_, said) => { if (said.Text.StartsWith("[brainspawn]")) _ = other.EvaluateAsync("write(true)"); };
        var together = 0; // the rounds in which the other tab wrote while this one read: now and then the list is complete before it has begun
        for (var round = 0; together < 4; round++)
        {
            Assert.True(round < 16, $"The other tab wrote in {together} of {round} rounds only.");
            var before = await other.EvaluateAsync<int>("window.writes");
            await app.ReloadAsync(40);
            await Assertions.Expect(app.Page.Locator(".chats a")).ToHaveCountAsync(20, new() { Timeout = 60_000 });
            if (await other.EvaluateAsync<int>("() => { write(false); return window.writes; }") > before + 20) together++; // 20 may still be from the round before
        }
        app.AssertClean();
    }

    /// <summary>The page is drawn again with each letter, and many times a second while an answer comes. What is complete must not be worked out again each time: with 40 long answers that took 0.2 s on a slow PC.</summary>
    [Fact]
    public async Task Writing_in_a_long_chat_is_as_quick_as_in_a_new_one()
    {
        await using var app = await AppRig.OpenAsync(site);
        var page = app.Page;
        await page.EvaluateAsync("""
            async () => {
                const folder = await (await navigator.storage.getDirectory()).getDirectoryHandle('chats', { create: true }), messages = [];
                const part = i => `## Part ${i}\n\nThis is **important** text with \`code\` and a [link](https://example.com/${i}). It goes on for a while, as real answers do.\n\n- first\n- second, with *stress*\n\n| Name | Value |\n|---|---|\n| one | ${i} |\n\n\`\`\`csharp\nfor (var i = 0; i < ${i}; i++) Console.WriteLine(i);\n\`\`\`\n`;
                for (let n = 0; n < 40; n++) messages.push({ role: 'user', text: 'Question ' + n }, { role: 'assistant', text: Array.from({ length: 8 }, (_, i) => part(n * 8 + i)).join('\n') });
                const file = await (await folder.getFileHandle('long.json', { create: true })).createWritable();
                await file.write(JSON.stringify({ id: 'long', title: 'Long', updated: '2026-12-20T10:00:00Z', messages })); await file.close();
            }
            """);
        await app.ReloadAsync();
        await page.Locator(".chats a").ClickAsync();
        await Assertions.Expect(page.Locator(".message.assistant table")).ToHaveCountAsync(320, new() { Timeout = 60_000 });
        await page.WaitForTimeoutAsync(1000);
        await page.EvaluateAsync("() => { window.blocked = 0; new PerformanceObserver(l => l.getEntries().forEach(e => window.blocked += e.duration)).observe({ type: 'longtask' }); }");
        // Other work on the computer can only make it slower: in the whole suite it was 134 ms once, alone 0 to 2 ms. So the best of three rounds counts.
        var each = double.MaxValue;
        for (var round = 0; round < 3 && each > 60; round++)
        {
            await page.Locator("#composer").FillAsync("");
            await page.WaitForTimeoutAsync(500);
            await page.EvaluateAsync("() => { window.blocked = 0; }");
            await page.Locator("#composer").PressSequentiallyAsync("Tell me a story please", new() { Delay = 30 });
            await page.WaitForTimeoutAsync(500);
            var now = await page.EvaluateAsync<double>("window.blocked") / 22;
            output.WriteLine($"blocked for {now:0} ms with each letter");
            each = Math.Min(each, now);
        }
        Assert.InRange(each, 0, 60);
        app.AssertClean();
    }

    /// <summary>How full a chat is. The engine's own count corrects what the page has estimated, and a reload does not lose that.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public async Task A_chat_says_how_full_it_is(bool phone)
    {
        await using var app = await OpenWithToyAsync(site, phone ? ColorScheme.Light : ColorScheme.Dark, phone);
        var (page, fill) = (app.Page, app.Page.Locator("#fill"));
        await Assertions.Expect(fill).ToHaveCountAsync(0);
        await page.EvaluateAsync("""
            async () => {
                const folder = await (await navigator.storage.getDirectory()).getDirectoryHandle('chats', { create: true });
                const file = await (await folder.getFileHandle('fill.json', { create: true })).createWritable();
                await file.write(JSON.stringify({ id: 'fill', title: 'Fill', updated: '2026-12-20T10:00:00Z', messages: [{ role: 'user', text: 'Tell me about a dog' }, { role: 'assistant', text: 'The dog ran to the big tree and saw a red ball. '.repeat(45).trim() }] }));
                await file.close();
            }
            """);
        await app.ReloadAsync();
        if (phone) await page.Locator(".topbar .only-small").ClickAsync();
        await page.Locator(".chats a").ClickAsync();
        await Assertions.Expect(fill).ToHaveTextAsync(new System.Text.RegularExpressions.Regex(@"^This chat is \d+% full$"));
        var guessed = await PercentAsync();
        Assert.InRange(guessed, 25, 60);
        await fill.ClickAsync();
        await Assertions.Expect(page.Locator("#fill-card")).ToContainTextAsync($"This chat is about {guessed}% full");
        await Assertions.Expect(page.Locator("#fill-card a")).ToHaveCountAsync(0); // the toy can't read more
        await app.ShotAsync($"chat-fill-{(phone ? "phone" : "desktop")}");

        await AskAsync(app, "And a cat");
        await page.Locator("#agree").ClickAsync();
        await Assertions.Expect(page.Locator("#again")).ToBeVisibleAsync(Slow);
        var counted = await PercentAsync();
        Assert.NotEqual(guessed, counted);
        output.WriteLine($"guessed {guessed} %, after the next answer {counted} %");
        await app.ReloadAsync();
        if (phone) await page.Locator(".topbar .only-small").ClickAsync();
        await page.Locator(".chats a").ClickAsync();
        await Assertions.Expect(fill).ToHaveTextAsync($"This chat is {counted}% full");
        await Assertions.Expect(page.Locator("#fill-card")).ToHaveCountAsync(0);
        app.AssertClean();

        async Task<int> PercentAsync() => int.Parse(System.Text.RegularExpressions.Regex.Match(await fill.InnerTextAsync(), @"\d+").Value);
    }

    [Fact]
    public async Task The_sidebar_marks_the_open_chat_and_nothing_else()
    {
        await using var app = await AppRig.OpenAsync(site);
        var page = app.Page;
        await page.EvaluateAsync("""
            async () => {
                const folder = await (await navigator.storage.getDirectory()).getDirectoryHandle('chats', { create: true });
                for (const title of ['Bread', 'Butter']) {
                    const file = await (await folder.getFileHandle(title + '.json', { create: true })).createWritable();
                    await file.write(JSON.stringify({ id: title, title, updated: '2026-12-20T10:00:00Z', messages: [{ role: 'user', text: title }, { role: 'assistant', text: 'Yes.' }] }));
                    await file.close();
                }
            }
            """);
        await app.ReloadAsync();
        await Assertions.Expect(page.Locator(".chats a")).ToHaveCountAsync(2);
        await MarkedAsync("New chat");
        await page.Locator(".chats a", new() { HasText = "Bread" }).ClickAsync();
        await MarkedAsync("Bread");
        await page.Locator(".sidebar .item[href='#/models']").ClickAsync();
        await MarkedAsync("Models");
        await page.Locator(".sidebar .item[href='#/']").ClickAsync(); // from another page it leads back to the open chat
        await MarkedAsync("Bread");
        await page.Locator(".chats a", new() { HasText = "Butter" }).ClickAsync();
        await MarkedAsync("Butter");
        await page.Locator(".sidebar .item[href='#/']").ClickAsync();
        await MarkedAsync("New chat");
        app.AssertClean();

        async Task MarkedAsync(string name)
        {
            await Assertions.Expect(page.Locator(".sidebar .item.active")).ToHaveTextAsync([name]); // for the eyes
            await Assertions.Expect(page.Locator(".sidebar [aria-current]")).ToHaveTextAsync([name]); // for a screen reader
        }
    }

    /// <summary>As version 0.2.0 saves them, without versions. One of them says something impossible about its place.</summary>
    [Fact]
    public async Task A_chat_from_before_opens_and_is_saved_as_a_file()
    {
        await using var app = await AppRig.OpenAsync(site);
        var page = app.Page;
        await page.EvaluateAsync("""
            async () => {
                const folder = await (await navigator.storage.getDirectory()).getDirectoryHandle('chats', { create: true });
                const save = async (id, title, messages) => { const file = await (await folder.getFileHandle(id + '.json', { create: true })).createWritable(); await file.write(JSON.stringify({ id, title, updated: '2026-12-20T10:00:00Z', messages })); await file.close(); };
                await save('old', 'What is 1/2 of 8?', [{ role: 'user', text: 'What is 1/2 of 8?' }, { role: 'assistant', text: '**4**', note: 'Qwen3 0.6B' }, { role: 'user', text: 'Sure?' }, { role: 'assistant', text: 'Yes.', note: 'Qwen3 0.6B · stopped', thought: 'Half of 8.', seconds: 2 }]);
                await save('odd', 'Odd', [{ role: 'user', text: 'One', after: 7 }, { role: 'assistant', text: 'Two', after: 1 }, { role: 'user', text: 'Three', after: -5 }]);
            }
            """);
        await app.ReloadAsync();
        await page.Locator(".chats a", new() { HasText = "Odd" }).ClickAsync();
        await Assertions.Expect(page.Locator(".message")).ToHaveCountAsync(3);
        await page.Locator(".chats a", new() { HasText = "What is" }).ClickAsync();
        await Assertions.Expect(page.Locator(".message")).ToHaveCountAsync(4);
        await Assertions.Expect(page.Locator(".versions")).ToHaveCountAsync(0);
        await page.Locator(".chats .item", new() { HasText = "What is" }).HoverAsync();
        await app.ShotAsync("chat-from-before");
        var download = await page.RunAndWaitForDownloadAsync(() => page.GetByRole(AriaRole.Button, new() { Name = "Save the chat What is 1/2 of 8? as a file" }).ClickAsync());
        Assert.Equal("What is 1 2 of 8.md", download.SuggestedFilename);
        Assert.Equal("""
            # What is 1/2 of 8?

            ## You

            What is 1/2 of 8?

            ## Answer

            **4**

            *Qwen3 0.6B*

            ## You

            Sure?

            ## Answer

            <details><summary>Thoughts</summary>

            Half of 8.

            </details>

            Yes.

            *Qwen3 0.6B · stopped*

            """.ReplaceLineEndings("\n"), await File.ReadAllTextAsync(await download.PathAsync()));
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
        await Assertions.Expect(page.Locator("#preset option:checked")).ToHaveTextAsync("Defaults");
        await page.Locator("#temperature").FillAsync("0");
        await Assertions.Expect(page.Locator("#chat-settings")).ToContainTextAsync("Creativity: none (0)");
        await app.ShotAsync("chat-settings");
        await AskAsync(app, "Tell me about a dog");
        await page.Locator("#agree").ClickAsync();
        await Assertions.Expect(again).ToBeVisibleAsync(Slow);
        var plain = await page.Locator(".message.assistant .prose").InnerTextAsync();
        Assert.Equal(plain, await AgainAsync());

        await page.Locator("#instructions").FillAsync("The dog is called Max. Max likes the sea.");
        var instructed = await AgainAsync();
        Assert.NotEqual(plain, instructed);
        await app.ReloadAsync();
        await page.Locator(".chats a", new() { HasText = "Tell me about a dog" }).ClickAsync();
        Assert.Equal(instructed, await AgainAsync());
        await page.Locator("#chat-settings-button").ClickAsync();
        await Assertions.Expect(page.Locator("#instructions")).ToHaveValueAsync("The dog is called Max. Max likes the sea.");
        await Assertions.Expect(page.Locator("#temperature")).ToHaveValueAsync("0");

        await page.Locator("#instructions").FillAsync("");
        await page.Locator("#longest-answer").SelectOptionAsync("512"); // the toy's own limit is 120
        var longer = await AgainAsync();
        Assert.True(longer.Length > plain.Length * 2 && longer.StartsWith(plain[..^5], StringComparison.Ordinal), $"Not a longer version of the same answer: {plain} --- {longer}");
        await page.Locator("#preset").SelectOptionAsync(new SelectOptionValue { Label = "Defaults" });
        await Assertions.Expect(page.Locator("#temperature")).ToHaveValueAsync("0.7");
        await Assertions.Expect(page.Locator("#longest-answer")).ToHaveValueAsync("0");
        Assert.NotEqual(plain, await AgainAsync());
        app.AssertClean();
    }

    /// <summary>"Hello!" came with "0 tokens/s" below it: a few words say nothing about the speed.</summary>
    [Theory]
    [InlineData(4, false)]
    [InlineData(40, true)]
    public async Task Only_a_longer_answer_says_how_fast_it_was(int longest, bool says)
    {
        await using var app = await OpenWithToyAsync(site, ColorScheme.Light, false);
        await app.Page.EvaluateAsync("longest => localStorage.setItem('brainspawn.chat.settings', JSON.stringify({ longestAnswer: longest }))", longest);
        await app.ReloadAsync();
        await AskAsync(app, "Tell me about a dog");
        await app.Page.Locator("#agree").ClickAsync();
        await Assertions.Expect(app.Page.Locator("#again")).ToBeVisibleAsync(Slow);
        var note = app.Page.Locator(".message.assistant .under .note");
        await Assertions.Expect(note).ToContainTextAsync("ended at the length limit");
        if (says) await Assertions.Expect(note).ToContainTextAsync("tokens/s");
        else await Assertions.Expect(note).Not.ToContainTextAsync("tokens/s");
        app.AssertClean();
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{\"temperature\":99,\"topP\":-1,\"longestAnswer\":-5,\"instructions\":null}")]
    public async Task Damaged_chat_settings_do_not_stop_the_chat(string saved)
    {
        await using var app = await AppRig.OpenAsync(site, "", ColorScheme.Light, 390, 780, true);
        await app.Page.EvaluateAsync("saved => localStorage.setItem('brainspawn.chat.settings', saved)", saved);
        await app.ReloadAsync();
        await app.Page.Locator("#chat-settings-button").ClickAsync();
        await Assertions.Expect(app.Page.Locator("#temperature")).ToHaveValueAsync(saved[0] == '{' ? "1.5" : "0.7"); // the slider ends there
        await Assertions.Expect(app.Page.Locator("#instructions")).ToHaveValueAsync("");
        await app.Page.Locator("#temperature").FillAsync("1");
        await app.Page.Locator("#chat-settings summary").ClickAsync();
        await app.ShotAsync("chat-settings-phone");
        await app.Page.Locator("#preset").SelectOptionAsync(new SelectOptionValue { Label = "Defaults" });
        await app.Page.Locator("#chat-settings").GetByRole(AriaRole.Button, new() { Name = "Close the chat settings" }).ClickAsync();
        await Assertions.Expect(app.Page.Locator("#chat-settings")).ToHaveCountAsync(0);
        Assert.Null(await app.Page.EvaluateAsync<string?>("localStorage.getItem('brainspawn.chat.settings')"));
        app.AssertClean();
    }

    [Fact]
    public async Task The_same_question_can_be_asked_twice()
    {
        await using var app = await OpenWithToyAsync(site);
        var (questions, answers) = (app.Page.Locator(".message.user"), app.Page.Locator(".message.assistant .under"));
        for (var time = 1; time <= 2; time++)
        {
            await AskAsync(app, "Hello");
            if (time == 1) await app.Page.Locator("#agree").ClickAsync();
            await app.Page.StopAsync();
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
        await app.Page.StopAsync();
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
        await app.Page.StopAsync();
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
        await app.ReloadAsync();
        await page.Locator("[data-looked=yes]").WaitForAsync();
        await Assertions.Expect(chats).ToHaveCountAsync(0);
        app.AssertClean();
    }

    /// <summary>An answer takes a moment to end. What is asked in that moment is asked, in the same chat or in a new one, and does not wait for a button.</summary>
    [Theory]
    [InlineData("#stop", 2)]
    [InlineData(".sidebar .item[href='#/']", 1)]
    public async Task What_is_asked_while_a_stopped_answer_is_ending_is_answered(string stops, int questions)
    {
        await using var app = await OpenWithToyAsync(site);
        var (page, writing) = (app.Page, app.Page.Locator(".writing"));
        await AskAsync(app, "Tell me about a dog");
        await page.Locator("#agree").ClickAsync();
        await Assertions.Expect(writing).ToBeVisibleAsync(Slow);
        await page.EvaluateAsync("""
            stops => {
                document.querySelector(stops).click();
                const composer = document.querySelector('#composer');
                composer.value = 'And a bird';
                composer.dispatchEvent(new Event('input', { bubbles: true }));
                composer.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter', bubbles: true, cancelable: true }));
            }
            """, stops);
        await Assertions.Expect(page.Locator(".bubble")).ToHaveCountAsync(questions, new() { Timeout = 15_000 });
        await Assertions.Expect(page.Locator(".bubble").Last).ToHaveTextAsync("And a bird");
        await Assertions.Expect(page.Locator(".message").Last.Locator(".prose")).ToBeVisibleAsync(Slow); // being written, or complete already
        await Assertions.Expect(page.GetByText("Not sent yet")).ToHaveCountAsync(0);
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
        await page.StopAsync();
        await Assertions.Expect(answers).ToHaveCountAsync(1, new() { Timeout = 15_000 });
        await AskAsync(app, "And a cat");
        await Assertions.Expect(writing).ToBeVisibleAsync(Slow);
        await page.EvaluateAsync("() => { document.querySelector(\".sidebar .item[href='#/']\").click(); document.querySelector('.chats a').click(); }");
        await Assertions.Expect(answers).ToHaveCountAsync(2, new() { Timeout = 15_000 });
        await Assertions.Expect(page.Locator(".bubble")).ToHaveTextAsync(["Tell me about a dog", "And a cat"]);
        app.AssertClean();
    }

    /// <summary>From then on the model gets a few sentences from the beginning. The chat itself stays as it is.</summary>
    [Fact]
    public async Task A_chat_that_is_too_long_for_its_model_is_shortened_for_it_and_keeps_every_message()
    {
        await using var app = await OpenWithToyAsync(site);
        var (page, gist, answers) = (app.Page, app.Page.Locator("#gist"), app.Page.Locator(".message.assistant:not(.writing):not(#activity)"));
        string Story(int times) => string.Join(" ", Enumerable.Repeat("The dog ran to the big tree and saw a red ball.", times));
        var asked = 0;
        for (; asked < 8 && await gist.CountAsync() == 0; asked++)
        {
            await AskAsync(app, $"{asked + 1}. {Story(asked == 0 ? 85 : 15)}"); // 4,000 letters, then 700
            if (asked == 0) await page.Locator("#agree").ClickAsync();
            await Assertions.Expect(answers).ToHaveCountAsync(asked + 1, new() { Timeout = 180_000 });
        }
        Assert.InRange(asked, 2, 5); // it reads 2,048 tokens
        await Assertions.Expect(page.Locator(".bubble")).ToHaveCountAsync(asked);
        await Assertions.Expect(gist.Locator(".prose")).ToBeHiddenAsync();
        await app.ShotAsync("chat-gist-closed");
        await gist.Locator("summary").ClickAsync();
        await Assertions.Expect(gist.Locator(".prose")).ToBeVisibleAsync();
        var inShort = await gist.Locator(".prose").InnerTextAsync();
        Assert.Contains("The dog ran to the big tree and saw a red ball.", inShort);
        await app.ShotAsync("chat-gist-open");
        var (line, message) = (await gist.BoundingBoxAsync(), await page.Locator(".message.assistant").First.BoundingBoxAsync());
        Assert.Equal((message!.X, message.Width), (line!.X, line.Width)); // in the column of the messages
        await page.SetViewportSizeAsync(390, 780);
        await Task.Delay(400);
        await gist.ScrollIntoViewIfNeededAsync();
        Assert.True(await page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= innerWidth"));
        await app.ShotAsync("chat-gist-narrow");
        await page.SetViewportSizeAsync(1280, 800);

        await app.ReloadAsync();
        await page.Locator(".chats a").First.ClickAsync();
        await Assertions.Expect(gist.Locator(".prose")).ToHaveTextAsync(inShort);
        await Assertions.Expect(page.Locator(".bubble")).ToHaveCountAsync(asked);
        await AskAsync(app, "And then?");
        await Assertions.Expect(answers).ToHaveCountAsync(asked + 1, new() { Timeout = 180_000 });
        await Assertions.Expect(gist.Locator(".prose")).ToHaveTextAsync(inShort); // it lasts for a while
        app.AssertClean();
    }

    /// <summary>The engine reads only the end of it. Without a word, the answers were wrong and nobody knew why.</summary>
    /// <summary>How many tokens a text has, only the engine knows. Digits are more than the page expects. When the engine has no room for all of it, the page shortens the beginning and asks again: the engine itself would leave it out.</summary>
    [Fact]
    public async Task A_chat_that_turns_out_too_long_is_shortened_and_asked_again()
    {
        await using var app = await OpenWithToyAsync(site);
        var (page, answers, refused) = (app.Page, app.Page.Locator(".message.assistant:not(.writing):not(#activity)"), new List<string>());
        page.Console += (_, m) => { if (m.Text.Contains("has no room for")) lock (refused) refused.Add(m.Text); };
        await AskAsync(app, "My name is Tim. " + string.Join(" ", Enumerable.Repeat("The dog ran to the big tree and saw a red ball.", 50)));
        await page.Locator("#agree").ClickAsync();
        await Assertions.Expect(answers).ToHaveCountAsync(1, new() { Timeout = 180_000 });
        await Assertions.Expect(page.Locator("#gist")).ToHaveCountAsync(0);
        await AskAsync(app, string.Concat(Enumerable.Range(0, 1300).Select(i => (char)('0' + i * 7 % 10))));
        await Assertions.Expect(answers).ToHaveCountAsync(2, new() { Timeout = 180_000 });
        lock (refused) Assert.Single(refused);
        await Assertions.Expect(page.Locator("#gist")).ToHaveCountAsync(1);
        await Assertions.Expect(page.Locator("#chat-error")).ToHaveCountAsync(0);
        app.AssertClean();
    }

    [Fact]
    public async Task A_message_that_is_too_long_for_the_model_is_said_to_be()
    {
        await using var app = await OpenWithToyAsync(site);
        var (page, note, answers) = (app.Page, app.Page.Locator("#too-long"), app.Page.Locator(".message.assistant:not(.writing):not(#activity)"));
        var much = string.Join(" ", Enumerable.Repeat("The dog ran to the big tree and saw a red ball.", 250)); // 12,000 letters, and it reads 2,048 tokens
        await page.Locator("#composer").FillAsync(much);
        await Assertions.Expect(note).ToContainTextAsync("Your message may be too long for Story toy, which can read about 1,500 words at once."); // while it can still be changed
        await Assertions.Expect(note).ToContainTextAsync("Try sending it in parts."); // it was not made for more, so no setting helps
        await app.ShotAsync("chat-too-long-before");
        await page.Locator("#composer").FillAsync("The dog ran to the big tree.");
        await Assertions.Expect(note).ToHaveCountAsync(0);
        await AskAsync(app, much);
        await page.Locator("#agree").ClickAsync();
        await Assertions.Expect(note).ToContainTextAsync("Your message may be too long for Story toy, which can read about 1,500 words at once.", new() { Timeout = 60_000 });
        await app.ShotAsync("chat-too-long");
        await Assertions.Expect(answers).ToHaveCountAsync(1, new() { Timeout = 360_000 }); // 125 s alone on the software chip of PIGEON, more beside another test. How fast it is, test-stats compares
        await Assertions.Expect(note).ToBeVisibleAsync(); // it explains the answer, too
        await page.SetViewportSizeAsync(390, 780);
        await Task.Delay(400);
        Assert.True(await page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= innerWidth"));
        await app.ShotAsync("chat-too-long-narrow");
        await page.SetViewportSizeAsync(1280, 800);
        await page.Locator(".sidebar nav a", new() { HasText = "New chat" }).ClickAsync();
        await AskAsync(app, "Tell me about a dog");
        await Assertions.Expect(answers).ToHaveCountAsync(1, new() { Timeout = 60_000 });
        await Assertions.Expect(note).ToHaveCountAsync(0);
        app.AssertClean();
    }

    /// <summary>
    /// Safari on an iPhone does so when memory runs out, and a page gets no chip again then (WebKit bug 331190). Here the worker's devices are ended for real, and what is made up is only that the browser has no other.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task When_the_browser_takes_the_chip_away_the_page_starts_over_once_and_asks_again(bool again)
    {
        await using var app = await OpenWithToyAsync(site);
        var page = app.Page;
        await app.Context.RouteAsync("**/main.classic.js", async route =>
        {
            var script = await route.FetchAsync();
            await route.FulfillAsync(new() { Response = script, Body = """
                if (typeof window === 'undefined') {
                    const devices = [], make = GPUAdapter.prototype.requestDevice, ask = GPU.prototype.requestAdapter; let gone = false;
                    GPU.prototype.requestAdapter = function (...a) { return gone ? Promise.resolve(null) : ask.apply(this, a); };
                    GPUAdapter.prototype.requestDevice = async function (...a) { const d = await make.apply(this, a); devices.push(d); return d; };
                    new BroadcastChannel('take').onmessage = () => { gone = true; devices.forEach(d => d.destroy()); };
                }

                """ + await script.TextAsync() });
        });
        await AskAsync(app, "Hello");
        await page.Locator("#agree").ClickAsync();
        await Assertions.Expect(page.Locator("#again")).ToBeVisibleAsync(Slow);

        await page.EvaluateAsync("again => { window.before = true; if (again) sessionStorage.setItem('brainspawn.answering.over', Math.floor(Date.now() / 1000)); new BroadcastChannel('take').postMessage(1); }", again);
        await AskAsync(app, "Tell me about a dog");
        if (again) // it has just done so
        {
            await Assertions.Expect(page.Locator("#chat-error")).ToContainTextAsync("Your browser took the graphics chip away", new() { Timeout = 60_000 });
            await app.ShotAsync("chip-gone");
            Assert.True(await page.EvaluateAsync<bool>("window.before === true"));
            await page.Locator("#reload-page").ClickAsync();
        }
        await Assertions.Expect(page.Locator(".message.assistant")).ToHaveCountAsync(2, new() { Timeout = Slow.Timeout }); // of the same chat, without another click
        await Assertions.Expect(page.Locator("#again")).ToBeVisibleAsync(Slow);
        Assert.False(await page.EvaluateAsync<bool>("window.before === true"));
        await Assertions.Expect(page.Locator(".message.user").Last).ToContainTextAsync("Tell me about a dog");
        await Assertions.Expect(page.Locator("#chat-error, #unanswered")).ToHaveCountAsync(0);
    }

    /// <summary>For measurements: the same page with the engine in a worker of its own tab.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_address_can_ask_for_a_worker_of_this_tab(bool own)
    {
        await using var app = await OpenWithToyAsync(site);
        if (own)
        {
            await AskOfAddressAsync(app, "worker=dedicated");
            await Assertions.Expect(app.Page.Locator("#model option:checked")).ToContainTextAsync("Story toy");
        }
        await AskAsync(app, "Hello");
        await app.Page.Locator("#agree").ClickAsync();
        await Assertions.Expect(app.Page.Locator("#again")).ToBeVisibleAsync(Slow);
        var cdp = await app.Context.NewCDPSessionAsync(app.Page);
        var targets = (await cdp.SendAsync("Target.getTargets"))!.Value.GetProperty("targetInfos").EnumerateArray().Select(t => t.GetProperty("type").GetString()).ToList();
        Assert.Equal(!own, targets.Contains("shared_worker"));
        if (own) Assert.NotEmpty(app.Page.Workers);
        app.AssertClean();
    }

    /// <summary>Whoever goes on with a chat of yesterday does not wait for the loading either. Lore measured 11.5 s to the first word there on 2026-12-29, and 0.8 s in a new chat.</summary>
    [Fact]
    public async Task An_old_chat_is_made_ready_with_the_first_letter_too()
    {
        await using var app = await OpenWithToyAsync(site);
        List<string> said = [];
        app.Page.Console += (_, m) => { if (m.Text.StartsWith("[chat]")) lock (said) said.Add(m.Text); };
        var box = app.Page.Locator("#composer");
        await box.FillAsync("Tell me about a dog");
        await box.PressAsync("Enter");
        await app.Page.Locator("#agree").ClickAsync();
        await Assertions.Expect(app.Page.Locator("#again")).ToBeVisibleAsync(Slow);
        await app.ReloadAsync();
        await app.Page.Locator(".sidebar .chats a").First.ClickAsync();
        await Assertions.Expect(app.Page.Locator(".message.assistant")).ToHaveCountAsync(1);
        await app.Page.WaitForTimeoutAsync(1500);
        lock (said) Assert.Empty(said); // who only reads has nothing loaded

        await box.PressSequentiallyAsync("And a cat");
        for (var i = 0; i < 600; i++) { lock (said) if (said.Count > 1) break; await app.Page.WaitForTimeoutAsync(100); }
        lock (said) Assert.Collection(said, one => Assert.StartsWith($"[chat] {Toy} was made ready before the question", one), two => Assert.Matches($@"^\[chat\] {Toy} has read \d{{2,}} tokens ahead, in", two)); // the old question and its answer
        await box.PressAsync("Enter");
        await Assertions.Expect(app.Page.Locator(".message.assistant:not(.writing) .under")).ToHaveCountAsync(2, new() { Timeout = Slow.Timeout });
        await box.PressSequentiallyAsync("And a bird");
        await app.Page.WaitForTimeoutAsync(1500);
        lock (said) Assert.Equal(2, said.Count); // now the engine knows this chat
        app.AssertClean();
    }

    /// <summary>The first answer does not wait for the loading when the model is loaded while the user still writes. One that is not here is not downloaded for that.</summary>
    [Fact]
    public async Task A_model_that_is_here_is_loaded_with_the_first_letter()
    {
        await using var app = await OpenWithToyAsync(site);
        List<string> said = [], asked = [];
        app.Page.Console += (_, m) => { if (m.Text.StartsWith("[chat]")) lock (said) said.Add(m.Text); };
        app.Page.Request += (_, r) => { if (r.Url.Contains(".gguf")) lock (asked) asked.Add(r.Url); };
        var box = app.Page.Locator("#composer");
        await box.PressSequentiallyAsync("Hel");
        await app.Page.WaitForTimeoutAsync(1500);
        lock (said) Assert.Empty(said);
        lock (asked) Assert.Empty(asked); // it is not here, and nobody has agreed to a download

        await box.PressAsync("Enter");
        await app.Page.Locator("#agree").ClickAsync();
        await Assertions.Expect(app.Page.Locator("#again")).ToBeVisibleAsync(Slow);
        lock (said) Assert.Empty(said);
        await app.ReloadAsync();
        await Assertions.Expect(app.Page.Locator("#model option:checked")).ToContainTextAsync("Story toy");

        await app.Page.WaitForTimeoutAsync(2000);
        lock (said) Assert.Empty(said); // whoever only opens the page has nothing loaded
        await box.PressSequentiallyAsync("Tell me about a dog", new() { Delay = 20 });
        for (var i = 0; i < 300; i++) { lock (said) if (said.Count > 0) break; await app.Page.WaitForTimeoutAsync(100); }
        await app.Page.WaitForTimeoutAsync(500);
        string line;
        lock (said) line = Assert.Single(said); // once, not for each letter
        Assert.StartsWith($"[chat] {Toy} was made ready before the question", line);
        // Whoever waits is told, unless it is a matter of a second.
        var took = double.Parse(System.Text.RegularExpressions.Regex.Match(line, @"in ([\d.]+) s").Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        if (took > 1.3) await Assertions.Expect(app.Page.Locator("#getting-ready")).ToHaveTextAsync("Story toy is ready");
        else if (took < 0.8) await Assertions.Expect(app.Page.Locator("#getting-ready")).ToHaveCountAsync(0);
        Assert.Equal("", await app.Page.EvaluateAsync<string>("() => { const left = e => Math.round(e.getBoundingClientRect().left), box = left(document.querySelector('.dock > .composer')); return [...document.querySelectorAll('.dock > *')].filter(e => e.offsetHeight && Math.abs(left(e) - box) > 1).map(e => (e.id || e.className) + ' at ' + left(e) + ', the message box at ' + box).join('; '); }"));
        await app.ShotAsync("chat-ready");
        await box.PressAsync("Enter");
        await Assertions.Expect(app.Page.Locator("#getting-ready")).ToHaveCountAsync(0);
        await Assertions.Expect(app.Page.Locator("#again")).ToBeVisibleAsync(Slow);
        await box.PressSequentiallyAsync("And a cat");
        await app.Page.WaitForTimeoutAsync(1000);
        lock (said) Assert.Single(said); // the chat is under way, and what the engine knows of it stays

        await AskOfAddressAsync(app, "warm=off"); // for measurements
        await Assertions.Expect(app.Page.Locator("#model option:checked")).ToContainTextAsync("Story toy");
        await box.PressSequentiallyAsync("A bird");
        await app.Page.WaitForTimeoutAsync(3000);
        lock (said) Assert.Single(said);

        // Choosing it is a sign, too. One that is only passed on the way is not loaded.
        await app.Page.EvaluateAsync("location.href = location.pathname");
        await Assertions.Expect(app.Page.Locator("#model option:checked")).ToContainTextAsync("Story toy");
        var other = await app.Page.Locator("#model option:not(:checked)").First.GetAttributeAsync("value");
        await app.Page.Locator("#model").SelectOptionAsync(other!);
        await app.Page.Locator("#model").SelectOptionAsync(Toy);
        for (var i = 0; i < 300; i++) { lock (said) if (said.Count > 1) break; await app.Page.WaitForTimeoutAsync(100); }
        await app.Page.WaitForTimeoutAsync(500);
        lock (said) { Assert.Equal(2, said.Count); Assert.StartsWith($"[chat] {Toy} was made ready", said[1]); }
        app.AssertClean();
    }

    /// <summary>?times=on tells where the time goes, for measurements. Also after the user has gone to a new chat, which must not lose what the address says.</summary>
    [Fact]
    public async Task The_times_are_told_when_the_address_asks_for_them()
    {
        await using var app = await OpenWithToyAsync(site);
        List<string> said = [];
        app.Page.Console += (_, m) => { if (m.Text.StartsWith("[times]")) lock (said) said.Add(m.Text); };
        await AskOfAddressAsync(app, "times=on");
        await Assertions.Expect(app.Page.Locator("#model option:checked")).ToContainTextAsync("Story toy");
        var box = app.Page.Locator("#composer");
        await box.FillAsync("Hello");
        await box.PressAsync("Enter");
        await app.Page.Locator("#agree").ClickAsync();
        await Assertions.Expect(app.Page.Locator("#again")).ToBeVisibleAsync(Slow);
        await CheckAsync();

        await app.Page.Locator(".sidebar .item[href='#/']").ClickAsync();
        await Assertions.Expect(app.Page.Locator(".message")).ToHaveCountAsync(0);
        await box.FillAsync("Hello again");
        await box.PressAsync("Enter");
        await Assertions.Expect(app.Page.Locator("#again")).ToBeVisibleAsync(Slow);
        await CheckAsync();
        app.AssertClean();

        async Task CheckAsync()
        {
            for (var i = 0; i < 50; i++) { lock (said) if (said.Count >= 2) break; await app.Page.WaitForTimeoutAsync(100); }
            lock (said)
            {
                Assert.Contains(said, s => s.Contains(" s to the first word: "));
                Assert.Matches(@"^\[times\] the engine: loading [\d.]+, pictures and the rest [\d.]+, \d+ tokens read in [\d.]+, \d+ written in [\d.]+$", Assert.Single(said, s => s.Contains("the engine: ")));
                said.Clear();
            }
        }
    }

    /// <summary>Whoever is quick sends the question while the model is being loaded.</summary>
    [Fact]
    public async Task A_question_that_comes_while_the_model_is_made_ready_is_answered()
    {
        await using var app = await OpenWithToyAsync(site);
        await AskAsync(app, "Hello");
        await app.Page.Locator("#agree").ClickAsync();
        await Assertions.Expect(app.Page.Locator("#again")).ToBeVisibleAsync(Slow);
        await app.ReloadAsync();
        await AskAsync(app, "Tell me about a dog"); // fills in the text and presses Enter at once
        await Assertions.Expect(app.Page.Locator("#again")).ToBeVisibleAsync(Slow);
        Assert.NotEmpty((await app.Page.Locator(".message:not(.user)").Last.InnerTextAsync()).Trim());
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
        await app.ReloadAsync();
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
        await Assertions.Expect(app.Page.Locator("#consent")).ToContainTextAsync("Qwen3 0.6B needs 639 MB, but there isn't enough space left");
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
        await Assertions.Expect(app.Page.Locator("#chat-error")).ToContainTextAsync("Story toy needs 1 MB, but there isn't enough space left", new() { Timeout = 60_000 });
        await app.ShotAsync("chat-disk-full");
        await app.GiveRoomAsync(500_000_000);
        await app.Page.Locator("#chat-error button").ClickAsync();
        await Assertions.Expect(app.Page.Locator("#again")).ToBeVisibleAsync(Slow);
        await Assertions.Expect(app.Page.Locator("#chat-error")).ToHaveCountAsync(0);
    }

    /// <summary>A Galaxy S24 is such a phone: Chrome has WebGPU there, and nothing for it to run on.</summary>
    [Fact]
    public async Task With_webgpu_but_no_chip_for_it_the_pages_say_so()
    {
        await using var app = await AppRig.OpenAsync(site);
        await app.Context.AddInitScriptAsync("if (window.GPU) GPU.prototype.requestAdapter = async () => null;");
        await app.ReloadAsync();
        await Assertions.Expect(app.Page.Locator("#crawls-here")).ToContainTextAsync("with this device's graphics chip");
        await app.Page.GotoAsync(app.Url + "#/models");
        await Assertions.Expect(app.Page.Locator("#cannot-run")).ToContainTextAsync("with this device's graphics chip");
        await Assertions.Expect(app.Page.Locator("#cannot-run strong")).ToHaveTextAsync("Models are very slow here");
        await app.ShotAsync("models-no-chip");
        app.AssertClean();
    }

    [Fact]
    public async Task Without_webgpu_the_chat_says_how_slow_it_is_and_offers_a_small_model()
    {
        await using var app = await AppRig.OpenAsync(site);
        await app.Context.AddInitScriptAsync("Object.defineProperty(Navigator.prototype, 'gpu', { get: () => undefined });");
        await app.ReloadAsync();
        await Assertions.Expect(app.Page.Locator("#crawls-here")).ToContainTextAsync("WebGPU");
        await Assertions.Expect(app.Page.Locator("#cannot-chat")).ToHaveCountAsync(0);
        await AskAsync(app, "Hello");
        await Assertions.Expect(app.Page.Locator("#consent")).ToContainTextAsync("SmolLM2 360M");
        await app.ShotAsync("chat-no-gpu");
        app.AssertClean();
    }

    [Fact]
    public async Task Without_webgpu_and_webgl_nothing_is_offered_that_cannot_work()
    {
        await using var app = await AppRig.OpenAsync(site);
        await app.Context.AddInitScriptAsync("Object.defineProperty(Navigator.prototype, 'gpu', { get: () => undefined }); const real = OffscreenCanvas.prototype.getContext; OffscreenCanvas.prototype.getContext = function (kind, ...more) { return kind.startsWith('webgl') ? null : real.call(this, kind, ...more); };");
        await app.ReloadAsync();
        await Assertions.Expect(app.Page.Locator("#cannot-chat")).ToContainTextAsync("WebGPU");
        await Assertions.Expect(app.Page.Locator("#crawls-here")).ToHaveCountAsync(0);
        await app.Page.GotoAsync(app.Url + "#/models");
        await Assertions.Expect(app.Page.Locator("#cannot-run strong")).ToHaveTextAsync("Models can't run here");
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
        await using var app = await AppRig.OpenOnDiskAsync(site);
        await app.GiveRoomAsync(roomMB * 1_000_000L);
        await app.Context.AddInitScriptAsync($$"""
            Object.defineProperty(Navigator.prototype, 'userAgent', { get: () => 'Mozilla/5.0 ({{system}})' });
            Object.defineProperty(Navigator.prototype, 'deviceMemory', { get: () => {{memory}} });
            Object.defineProperty(GPUSupportedLimits.prototype, 'maxBufferSize', { get: () => {{buffer:0}} });
            window.named = [];
            new MutationObserver(() => { const now = document.querySelector('#model')?.value; if (now !== undefined && now !== window.named.at(-1)) window.named.push(now); }).observe(document, { subtree: true, childList: true, attributes: true });
            """);
        await app.ReloadAsync();
        var model = app.Page.Locator("#model");
        await Assertions.Expect(app.Page.Locator(".chat")).ToHaveAttributeAsync("data-looked", "yes", new() { Timeout = 20_000 });
        await Assertions.Expect(model).ToHaveValueAsync(expected);
        Assert.Equal([expected], (await app.Page.EvaluateAsync<string[]>("window.named")).Where(name => name.Length > 0)); // no other one before the device was known
        await model.SelectOptionAsync(Toy);
        await app.ReloadAsync();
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
        await app.ReloadAsync();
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
