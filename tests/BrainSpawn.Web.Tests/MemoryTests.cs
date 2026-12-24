using Microsoft.Playwright;

namespace BrainSpawn.Web.Tests;

/// <summary>What an assistant remembers: the user sees all of it, and can change and delete it.</summary>
public class MemoryTests(Site site) : IClassFixture<Site>
{
    const string Toy = "tinystories:260k";

    static Task<AppRig> OpenAsync(Site site, bool phone = false) => AppRig.OpenAsync(site, "", phone ? ColorScheme.Light : ColorScheme.Dark, phone ? 360 : 1280, phone ? 740 : 860, phone);

    static async Task MakeAsync(IPage page, string name, string? model = null)
    {
        await page.EvaluateAsync("location.hash = '#/assistants/new'");
        await page.Locator("#assistant-name").FillAsync(name);
        if (model is not null)
        {
            await page.Locator("#temperature").FillAsync("0");
            await page.Locator("#assistant-model").SelectOptionAsync(model);
        }
        await page.Locator("#assistant-save").ClickAsync();
        await Assertions.Expect(page.Locator($"[data-assistant='{name}']")).ToBeVisibleAsync();
    }

    static ILocator Notes(IPage page) => page.Locator("#memories [data-memory] > span:first-child > span:first-child");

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
        await page.GetByRole(AriaRole.Button, new() { Name = "Always tell it: The user likes tea." }).ClickAsync();
        await Assertions.Expect(Notes(page)).ToHaveTextAsync(["The user likes tea.", "The user is called Zoë.", "The user has <b>two</b> cats."]);
        await page.GetByRole(AriaRole.Button, new() { Name = "Change: The user has <b>two</b> cats." }).ClickAsync();
        await app.ShotAsync("memory-change");
        await page.Locator("#memory-edit").FillAsync("The user has three cats.");
        await page.Locator("#memory-edit").PressAsync("Enter");
        await page.GetByRole(AriaRole.Button, new() { Name = "Forget: The user is called Zoë." }).ClickAsync();
        await Assertions.Expect(Notes(page)).ToHaveTextAsync(["The user likes tea.", "The user has three cats."]);
        await app.ShotAsync("memory");

        await page.ReloadAsync();
        await Assertions.Expect(Notes(page)).ToHaveTextAsync(["The user likes tea.", "The user has three cats."]);
        await Assertions.Expect(page.Locator("[data-memory] [aria-pressed=true]")).ToHaveCountAsync(1);
        await page.Locator("#forget-all").ClickAsync();
        await page.Locator("#forget-agree").ClickAsync();
        await Assertions.Expect(page.Locator("#memory-empty")).ToBeVisibleAsync();
        await page.ReloadAsync();
        await Assertions.Expect(page.Locator("#memory-empty")).ToBeVisibleAsync();
        app.AssertClean();
    }

    /// <summary>With a real model. At temperature 0 the same words in give the same words out, so the answers show what the model was told.</summary>
    [Fact]
    public async Task What_it_remembers_is_told_to_the_model_in_a_new_chat_only()
    {
        await using var app = await OpenAsync(site);
        var page = app.Page;
        async Task<string> AskAsync(string text)
        {
            await page.Locator("#composer").FillAsync(text);
            await page.Locator("#composer").PressAsync("Enter");
            await page.Locator("#agree").Or(page.Locator("#activity")).Or(page.Locator(".message.assistant")).First.WaitForAsync();
            if (await page.Locator("#agree").IsVisibleAsync()) await page.Locator("#agree").ClickAsync();
            await Assertions.Expect(page.Locator("#again")).ToBeVisibleAsync(new() { Timeout = 90_000 });
            return await page.Locator(".message.assistant .prose").Last.InnerTextAsync();
        }
        async Task ChatAsync(string name)
        {
            await page.EvaluateAsync("location.hash = '#/assistants'");
            await page.GetByRole(AriaRole.Button, new() { Name = "Chat with " + name }).ClickAsync();
            await Assertions.Expect(page.Locator(".welcome h1")).ToHaveTextAsync(name);
        }
        const string Question = "Tell me about a dog";
        await MakeAsync(page, "Dot", Toy);
        await ChatAsync("Dot");
        var before = await AskAsync(Question);
        await page.GetByRole(AriaRole.Button, new() { Name = "Remember this message" }).ClickAsync();
        await Assertions.Expect(page.Locator("#noted")).ToContainTextAsync("Noted for later: The user said: " + Question);
        await app.ShotAsync("memory-noted");
        await page.Locator("#again").ClickAsync();
        await Assertions.Expect(page.Locator(".versions")).ToHaveTextAsync("2 / 2", new() { Timeout = 90_000 });
        Assert.Equal(before, await page.Locator(".message.assistant .prose").Last.InnerTextAsync()); // it is in this chat anyway

        await page.ReloadAsync(); // as after a restart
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
