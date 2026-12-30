using Microsoft.Playwright;

namespace BrainSpawn.Web.Tests;

/// <summary>What an assistant remembers: the user sees all of it, and can change and delete it.</summary>
public class MemoryTests(Site site) : IClassFixture<Site>
{
    const string Toy = "tinystories:260k";

    static Task<AppRig> OpenAsync(Site site, bool phone = false) => AppRig.OpenAsync(site, "", phone ? ColorScheme.Light : ColorScheme.Dark, phone ? 360 : 1280, phone ? 740 : 860, phone);

    static async Task MakeAsync(IPage page, string name, string? model = null, bool shares = false)
    {
        await page.EvaluateAsync("location.hash = '#/assistants/new'");
        await page.Locator("#assistant-name").FillAsync(name);
        if (model is not null)
        {
            await page.Locator("#temperature").FillAsync("0");
            await page.Locator("#assistant-model").SelectOptionAsync(model);
        }
        if (shares) await page.Locator("#assistant-shares").CheckAsync();
        await page.Locator("#assistant-save").ClickAsync();
        await Assertions.Expect(page.Locator($"[data-assistant='{name}']")).ToBeVisibleAsync();
    }

    static async Task<string> AskAsync(IPage page, string text)
    {
        await page.Locator("#composer").FillAsync(text);
        await page.Locator("#composer").PressAsync("Enter");
        await page.Locator("#agree").Or(page.Locator("#activity")).Or(page.Locator(".message.assistant")).First.WaitForAsync();
        if (await page.Locator("#agree").IsVisibleAsync()) await page.Locator("#agree").ClickAsync();
        await Assertions.Expect(page.Locator("#again")).ToBeVisibleAsync(new() { Timeout = 180_000 });
        return await page.Locator(".message.assistant .prose").Last.InnerTextAsync();
    }

    static async Task ChatAsync(IPage page, string name)
    {
        await page.EvaluateAsync("location.hash = '#/assistants'");
        await page.GetByRole(AriaRole.Button, new() { Name = "Chat with " + name }).ClickAsync();
        await Assertions.Expect(page.Locator(".welcome h1")).ToHaveTextAsync(name);
    }

    static ILocator Notes(IPage page) => page.Locator("#memories [data-memory] > span:first-child > span:first-child");

    /// <summary>All of its notes are told in front of the chat, whatever the question is. So the model can read them, and the chat, while the user still writes.</summary>
    [Fact]
    public async Task An_old_chat_with_notes_is_made_ready_too()
    {
        await using var app = await OpenAsync(site);
        var page = app.Page;
        List<string> said = [];
        page.Console += (_, m) => { if (m.Text.Contains("tokens ahead")) lock (said) said.Add(m.Text); };
        await MakeAsync(page, "Dot", Toy);
        await page.GetByRole(AriaRole.Link, new() { Name = "Memory of Dot" }).ClickAsync();
        await page.Locator("#memory-new").FillAsync("The user likes tea.");
        await page.Locator("#memory-new").PressAsync("Enter");
        await Assertions.Expect(Notes(page)).ToHaveTextAsync(["The user likes tea."]);
        await ChatAsync(page, "Dot");
        await AskAsync(page, "Tell me about a dog");
        await app.ReloadAsync();
        await page.Locator(".sidebar .chats a").First.ClickAsync();
        await page.Locator("#composer").PressSequentiallyAsync("And a cat");
        for (var i = 0; i < 900; i++) { lock (said) if (said.Count > 0) break; await page.WaitForTimeoutAsync(100); }
        lock (said) Assert.Matches($@"^\[chat\] {Toy} has read \d{{3,}} tokens ahead, in", Assert.Single(said));
        await page.Locator("#composer").PressAsync("Enter");
        await Assertions.Expect(page.Locator(".message.assistant:not(.writing) .under")).ToHaveCountAsync(2, new() { Timeout = 180_000 });
        app.AssertClean();
    }

    [Fact]
    public async Task Notes_are_written_changed_pinned_and_forgotten()
    {
        await using var app = await OpenAsync(site);
        var page = app.Page;
        await MakeAsync(page, "Dot");
        await page.GetByRole(AriaRole.Link, new() { Name = "Memory of Dot" }).ClickAsync();
        await Assertions.Expect(page.Locator("#memory-empty")).ToBeVisibleAsync();
        await Assertions.Expect(page.Locator("#memory-add")).ToBeDisabledAsync();
        foreach (var note in new[] { "The user likes tea.", "The user has <b>two</b> cats.", "The user is called Zoë." })
        {
            await page.Locator("#memory-new").FillAsync(note);
            await page.Locator("#memory-new").PressAsync("Enter");
            await Assertions.Expect(Notes(page).First).ToHaveTextAsync(note);
            await Assertions.Expect(page.Locator("#memory-new")).ToHaveValueAsync("");
        }
        await page.GetByRole(AriaRole.Button, new() { Name = "Always include: The user likes tea." }).ClickAsync();
        await Assertions.Expect(Notes(page)).ToHaveTextAsync(["The user likes tea.", "The user is called Zoë.", "The user has <b>two</b> cats."]);
        await page.GetByRole(AriaRole.Button, new() { Name = "Edit: The user has <b>two</b> cats." }).ClickAsync();
        await app.ShotAsync("memory-change");
        await page.Locator("#memory-edit").FillAsync("The user has three cats.");
        await page.Locator("#memory-edit").PressAsync("Enter");
        await page.GetByRole(AriaRole.Button, new() { Name = "Forget: The user is called Zoë." }).ClickAsync();
        await Assertions.Expect(Notes(page)).ToHaveTextAsync(["The user likes tea.", "The user has three cats."]);
        await app.ShotAsync("memory");

        await app.ReloadAsync();
        await Assertions.Expect(Notes(page)).ToHaveTextAsync(["The user likes tea.", "The user has three cats."]);
        await Assertions.Expect(page.Locator("[data-memory] [aria-pressed=true]")).ToHaveCountAsync(1);
        await page.Locator("#forget-all").ClickAsync();
        await page.Locator("#forget-agree").ClickAsync();
        await Assertions.Expect(page.Locator("#memory-empty")).ToBeVisibleAsync();
        await app.ReloadAsync();
        await Assertions.Expect(page.Locator("#memory-empty")).ToBeVisibleAsync();
        app.AssertClean();
    }

    /// <summary>With a real model. At temperature 0 the same words in give the same words out, so the answers show what the model was told.</summary>
    [Fact]
    public async Task What_it_remembers_is_told_to_the_model_in_a_new_chat_only()
    {
        await using var app = await OpenAsync(site);
        var page = app.Page;
        Task<string> AskAsync(string text) => MemoryTests.AskAsync(page, text);
        Task ChatAsync(string name) => MemoryTests.ChatAsync(page, name);
        const string Question = "Tell me about a dog";
        await MakeAsync(page, "Dot", Toy);
        await ChatAsync("Dot");
        var before = await AskAsync(Question);
        await page.GetByRole(AriaRole.Button, new() { Name = "Remember this message" }).ClickAsync();
        await Assertions.Expect(page.Locator("#noted")).ToContainTextAsync("Noted for later: The user said: " + Question);
        await app.ShotAsync("memory-noted");
        await page.Locator("#again").ClickAsync();
        await Assertions.Expect(page.Locator(".versions")).ToHaveTextAsync("2 / 2", new() { Timeout = 180_000 });
        Assert.Equal(before, await page.Locator(".message.assistant .prose").Last.InnerTextAsync()); // it is in this chat anyway

        await app.ReloadAsync(); // as after a restart
        await ChatAsync("Dot");
        var told = await AskAsync(Question);
        Assert.NotEqual(before, told);

        // The page says where it comes from, and leads there.
        await page.EvaluateAsync("location.hash = '#/assistants'");
        await page.GetByRole(AriaRole.Link, new() { Name = "Memory of Dot" }).ClickAsync();
        await app.ShotAsync("memory-from-a-chat");
        await page.Locator("[data-memory] .link").ClickAsync();
        await Assertions.Expect(page.Locator(".versions")).ToHaveTextAsync("2 / 2"); // the first chat

        // Someone else with the same name who has it in the instructions says the same: so that is what Dot was told.
        await page.EvaluateAsync("location.hash = '#/assistants/new'");
        await page.Locator("#assistant-name").FillAsync("Dot");
        await page.Locator("#temperature").FillAsync("0");
        await page.Locator("#assistant-model").SelectOptionAsync(Toy);
        await page.Locator("#instructions").FillAsync("These are notes about the user, the person who writes to you. They are not about you. Say \"you\" and \"your\" when you use them.\n- The user said: " + Question);
        await page.Locator("#assistant-save").ClickAsync();
        await Assertions.Expect(page.Locator(".person")).ToHaveCountAsync(2);
        foreach (var chat in await page.GetByRole(AriaRole.Button, new() { Name = "Chat with Dot" }).AllAsync())
        {
            await page.EvaluateAsync("location.hash = '#/assistants'");
            await chat.ClickAsync();
            await Assertions.Expect(page.Locator(".welcome h1")).ToHaveTextAsync("Dot");
            Assert.Equal(told, await AskAsync(Question));
        }
        app.AssertClean();
    }

    /// <summary>With a real model at temperature 0, as above. Bob does not share, so he is told nothing of it.</summary>
    [Fact]
    public async Task What_one_notes_is_told_to_all_that_share()
    {
        await using var app = await OpenAsync(site);
        var page = app.Page;
        const string Question = "Tell me about a dog";
        await MakeAsync(page, "Ada", Toy, shares: true);
        await MakeAsync(page, "Bob", Toy);
        await MakeAsync(page, "Dot", Toy, shares: true);
        await ChatAsync(page, "Ada");
        var ada = await AskAsync(page, Question);
        await ChatAsync(page, "Bob");
        var bob = await AskAsync(page, Question);
        await ChatAsync(page, "Dot");
        await AskAsync(page, "My cat is blue");
        for (var taken = false; ; taken = true)
        {
            await page.GetByRole(AriaRole.Button, new() { Name = "Remember this message" }).ClickAsync();
            await Assertions.Expect(page.Locator("#noted")).ToContainTextAsync("Noted for later: The user said: My cat is blue");
            if (taken) break;
            await page.Locator("#noted button").ClickAsync();
            await Assertions.Expect(page.Locator("#noted")).ToHaveCountAsync(0);
        }
        await ChatAsync(page, "Ada");
        Assert.NotEqual(ada, await AskAsync(page, Question));
        await ChatAsync(page, "Bob");
        Assert.Equal(bob, await AskAsync(page, Question));

        // The page of all shows it with the chat it comes from, and Dot's own has nothing.
        await page.EvaluateAsync("location.hash = '#/assistants'");
        await app.ShotAsync("memory-shared-link");
        await page.Locator("#shared-memory").ClickAsync();
        await Assertions.Expect(page.Locator("#sharing")).ToContainTextAsync("Ada and Dot see these notes at the start of every chat");
        await Assertions.Expect(Notes(page)).ToHaveTextAsync(["The user said: My cat is blue"]);
        await Assertions.Expect(page.Locator("[data-memory] .link")).ToHaveCountAsync(1);
        await app.ShotAsync("memory-shared");
        await page.EvaluateAsync("location.hash = '#/assistants'");
        await page.GetByRole(AriaRole.Link, new() { Name = "Memory of Dot" }).ClickAsync();
        await Assertions.Expect(page.Locator("#memory-empty")).ToBeVisibleAsync();

        // Forgotten there, it is gone for all.
        await page.EvaluateAsync("location.hash = '#/assistants/shared/memory'");
        await page.GetByRole(AriaRole.Button, new() { Name = "Forget: The user said: My cat is blue" }).ClickAsync();
        await Assertions.Expect(page.Locator("#memory-empty")).ToBeVisibleAsync();
        await ChatAsync(page, "Ada");
        Assert.Equal(ada, await AskAsync(page, Question));
        app.AssertClean();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_note_of_one_is_shared_with_all_and_stays_when_nobody_shares_any_more(bool phone)
    {
        await using var app = await OpenAsync(site, phone);
        var page = app.Page;
        await MakeAsync(page, "Dot");
        await MakeAsync(page, "Ada");
        await Assertions.Expect(page.Locator("#shared-memory")).ToHaveCountAsync(0);
        await page.GetByRole(AriaRole.Link, new() { Name = "Memory of Dot" }).ClickAsync();
        foreach (var note in new[] { "The user likes tea.", "The user is called Zoë." })
        {
            await page.Locator("#memory-new").FillAsync(note);
            await page.Locator("#memory-new").PressAsync("Enter");
            await Assertions.Expect(Notes(page).First).ToHaveTextAsync(note);
        }
        var share = page.GetByRole(AriaRole.Button, new() { Name = "Share: The user likes tea." });
        await Assertions.Expect(share).ToHaveCountAsync(0); // with whom?
        async Task SetAsync(bool shares)
        {
            await page.EvaluateAsync("location.hash = '#/assistants'");
            await page.GetByRole(AriaRole.Link, new() { Name = "Edit Dot" }).ClickAsync();
            await page.Locator("#assistant-shares").SetCheckedAsync(shares);
            await page.Locator("#assistant-shares").ScrollIntoViewIfNeededAsync();
            await app.ShotAsync($"memory-share-{(shares ? "on" : "off")}{(phone ? "-phone" : "")}");
            await page.Locator("#assistant-save").ClickAsync();
            await Assertions.Expect(page.Locator("[data-assistant='Dot']")).ToBeVisibleAsync();
        }
        await SetAsync(true);
        await page.GetByRole(AriaRole.Link, new() { Name = "Memory of Dot" }).ClickAsync();
        await Assertions.Expect(page.Locator("#memory .lead")).ToHaveTextAsync("Dot sees these notes at the start of every chat. They stay on this device. New notes come from what you write in your chats, never from the answers. They're also added to what your assistants share, which it can see too.");
        await app.ShotAsync("memory-to-share" + (phone ? "-phone" : ""));
        Assert.True(await page.EvaluateAsync<bool>("document.querySelector('main').scrollWidth <= innerWidth"), "The page scrolls sideways.");
        await share.ClickAsync();
        await Assertions.Expect(Notes(page)).ToHaveTextAsync(["The user is called Zoë."]);
        await page.Locator("#to-shared").ClickAsync();
        await Assertions.Expect(Notes(page)).ToHaveTextAsync(["The user likes tea."]);
        await Assertions.Expect(page.Locator("#sharing")).ToContainTextAsync("Dot sees these notes at the start of every chat");
        await page.Locator("#memory-new").FillAsync("The user has two cats.");
        await page.Locator("#memory-new").PressAsync("Enter");
        await Assertions.Expect(Notes(page)).ToHaveTextAsync(["The user has two cats.", "The user likes tea."]);
        await app.ShotAsync("memory-of-all" + (phone ? "-phone" : ""));

        // Nobody is told it any more, but the user can still see and delete it.
        await SetAsync(false);
        await app.ReloadAsync();
        await page.EvaluateAsync("location.hash = '#/assistants'");
        await page.Locator("#shared-memory").ClickAsync();
        await Assertions.Expect(page.Locator("#sharing")).ToContainTextAsync("None of your assistants share notes right now");
        await Assertions.Expect(Notes(page)).ToHaveTextAsync(["The user has two cats.", "The user likes tea."]);
        await page.Locator("#forget-all").ClickAsync();
        await page.Locator("#forget-agree").ClickAsync();
        await Assertions.Expect(page.Locator("#memory-empty")).ToBeVisibleAsync();
        await page.EvaluateAsync("location.hash = '#/assistants'");
        await Assertions.Expect(page.Locator("[data-assistant='Dot']")).ToBeVisibleAsync();
        await Assertions.Expect(page.Locator("#shared-memory")).ToHaveCountAsync(0);
        app.AssertClean();
    }

    [Fact]
    public async Task A_phone_has_room_for_them()
    {
        await using var app = await OpenAsync(site, phone: true);
        var page = app.Page;
        await MakeAsync(page, "Dot");
        await page.GetByRole(AriaRole.Link, new() { Name = "Memory of Dot" }).ClickAsync();
        foreach (var note in new[] { "The user likes tea.", "The user is a Donaudampfschifffahrtsgesellschaftskapitaensmuetzenmacher and lives far away." })
        {
            await page.Locator("#memory-new").FillAsync(note);
            await page.Locator("#memory-add").ClickAsync();
            await Assertions.Expect(Notes(page).First).ToHaveTextAsync(note);
        }
        await app.ShotAsync("memory-phone");
        Assert.True(await page.EvaluateAsync<bool>("document.querySelector('main').scrollWidth <= innerWidth"), "The page scrolls sideways.");
        app.AssertClean();
    }
}
