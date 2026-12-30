using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Playwright;

namespace BrainSpawn.Web.Tests;

/// <summary>Chats about the same thing, with instructions and files that all of them know.</summary>
public class ProjectsTests(Site site, Xunit.Abstractions.ITestOutputHelper output) : IClassFixture<Site>
{
    static readonly LocatorAssertionsToBeVisibleOptions Slow = new() { Timeout = 180_000 };
    static FilePayload Of(string name, string text) => new() { Name = name, MimeType = "text/plain", Buffer = Encoding.UTF8.GetBytes(text) };

    static Task GoAsync(IPage page, string hash) => page.EvaluateAsync("h => { location.hash = h; }", hash);

    static async Task<int> DocumentsAsync(IPage page) => await page.EvaluateAsync<int>("""
        async () => {
            let count = 0;
            for await (const name of (await (await navigator.storage.getDirectory()).getDirectoryHandle('documents', { create: true })).keys()) if (name.endsWith('.json')) count++;
            return count;
        }
        """);

    /// <summary>How many chats belong to a project, as they are stored.</summary>
    static async Task StoredAsync(IPage page, int belong)
    {
        for (var i = 0; ; await Task.Delay(100))
        {
            var now = await page.EvaluateAsync<int>("""
                async () => {
                    let count = 0;
                    for await (const [name, file] of (await (await navigator.storage.getDirectory()).getDirectoryHandle('chats')).entries())
                        if (name.endsWith('.json')) try { if (JSON.parse(await (await file.getFile()).text()).project) count++; } catch { } // being written
                    return count;
                }
                """);
            if (now == belong) return;
            Assert.True(++i < 50, $"{now} stored chats belong to a project, and not {belong}.");
        }
    }

    static async Task CreateAsync(IPage page, string name)
    {
        await GoAsync(page, "#/projects");
        await Assertions.Expect(page.Locator("#projects")).ToHaveAttributeAsync("data-looked", "yes", new() { Timeout = 60_000 });
        await page.Locator("#project-new-name").FillAsync(name);
        await page.Locator("#project-new-name").PressAsync("Enter");
        await Assertions.Expect(page).ToHaveURLAsync(new Regex("#/projects/[0-9a-f]{32}$"));
        await Assertions.Expect(page.Locator("#project h1")).ToHaveTextAsync(name);
    }

    static async Task WriteAsync(ILocator field, string text)
    {
        await field.FillAsync(text);
        await field.PressAsync("Tab"); // a text counts when its field is left
    }

    static async Task<string> AnswerAsync(IPage page, Func<Task> ask)
    {
        var again = page.Locator("#again");
        await ask();
        await Assertions.Expect(again).ToHaveCountAsync(0);
        await Assertions.Expect(again).ToBeVisibleAsync(Slow);
        return await page.Locator(".message.assistant .prose").Last.InnerTextAsync();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Its_chats_know_its_instructions_and_files(bool phone)
    {
        await using var app = await AppRig.OpenAsync(site, "projects", phone ? ColorScheme.Light : ColorScheme.Dark, phone ? 360 : 1280, phone ? 740 : 860, phone);
        var (page, look) = (app.Page, phone ? "phone" : "desktop");
        await Assertions.Expect(page.Locator("#projects")).ToHaveAttributeAsync("data-looked", "yes", new() { Timeout = 60_000 });
        await app.ShotAsync("projects-none-" + look);
        await CreateAsync(page, "The house by the sea");
        await WriteAsync(page.Locator("#project-instructions"), "The dog is called Max. Max likes the sea.");
        await page.Locator("#project-files").SetInputFilesAsync([Of("door.txt", "The code of the door is 4711."), new FilePayload { Name = "photo.png", MimeType = "image/png", Buffer = [1, 2, 3] }]);
        await Assertions.Expect(page.Locator("#project [data-file='door.txt']")).ToBeVisibleAsync();
        await Assertions.Expect(page.Locator("#project")).ToContainTextAsync("Projects can't have pictures yet.");
        await app.ReloadAsync();
        await Assertions.Expect(page.Locator("#project-instructions")).ToHaveValueAsync("The dog is called Max. Max likes the sea.", new() { Timeout = 60_000 });
        await Assertions.Expect(page.Locator("#project [data-file]")).ToHaveCountAsync(1);

        await page.Locator("#project-chat").ClickAsync();
        await Assertions.Expect(page.Locator("#in-project")).ToHaveTextAsync("The house by the sea");
        await page.Locator("#model").SelectOptionAsync("tinystories:260k", new() { Timeout = 60_000 });
        await page.Locator("#chat-settings-button").ClickAsync();
        await page.Locator("#temperature").FillAsync("0");
        await page.Locator("#chat-settings-button").ClickAsync();
        await app.ShotAsync("project-chat-" + look);
        var told = await AnswerAsync(page, async () =>
        {
            await page.Locator("#composer").FillAsync("What is the code of the door?");
            await page.Locator("#composer").PressAsync("Enter");
            await page.Locator("#agree").ClickAsync();
        });
        await Assertions.Expect(page.Locator(".from-file summary")).ToContainTextAsync("Read all of door.txt");

        await page.Locator("#in-project").ClickAsync();
        await Assertions.Expect(page.Locator("#project-chats [data-chat='What is the code of the door?']")).ToBeVisibleAsync();
        await app.ShotAsync("project-" + look);
        Assert.True(await page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= innerWidth"));
        await WriteAsync(page.Locator("#project-instructions"), "");
        await page.Locator("#project-chats a").ClickAsync();
        Assert.NotEqual(told, await AnswerAsync(page, () => page.Locator("#again").ClickAsync())); // at temperature 0 only what it is told makes a difference
        await page.Locator("#in-project").ClickAsync();
        await WriteAsync(page.Locator("#project-instructions"), "The dog is called Max. Max likes the sea.");
        await page.Locator("#project-chats a").ClickAsync();
        Assert.Equal(told, await AnswerAsync(page, () => page.Locator("#again").ClickAsync()));

        await page.Locator("#in-project").ClickAsync();
        await page.Locator("#project-delete").ClickAsync();
        await Assertions.Expect(page.Locator("#project-consent")).ToContainTextAsync("Its chats stay");
        await page.Locator("#project-delete-agree").ClickAsync();
        await Assertions.Expect(page.Locator("#my-projects")).ToHaveCountAsync(0);
        for (var i = 0; await DocumentsAsync(page) > 0; await Task.Delay(100)) Assert.True(++i < 50, "Its files are still there.");
        if (phone) await page.Locator(".topbar .only-small").ClickAsync();
        await page.Locator(".chats a").ClickAsync();
        await Assertions.Expect(page.Locator(".message.user")).ToContainTextAsync("What is the code of the door?");
        await Assertions.Expect(page.Locator("#in-project")).ToHaveCountAsync(0);
        app.AssertClean();
    }

    [Fact]
    public async Task A_chat_is_moved_into_one_and_out_again()
    {
        await using var app = await AppRig.OpenAsync(site, "projects");
        var page = app.Page;
        await Assertions.Expect(page.Locator("#projects")).ToHaveAttributeAsync("data-looked", "yes", new() { Timeout = 60_000 });
        await page.EvaluateAsync("""
            async () => {
                const folder = await (await navigator.storage.getDirectory()).getDirectoryHandle('chats', { create: true });
                for (const [id, title] of [['a', 'The boat'], ['b', 'The garden']]) {
                    const file = await (await folder.getFileHandle(id.repeat(32) + '.json', { create: true })).createWritable();
                    await file.write(JSON.stringify({ id: id.repeat(32), title, updated: '2026-12-20T10:00:00Z', messages: [{ role: 'user', text: title }, { role: 'assistant', text: 'Hello!' }] }));
                    await file.close();
                }
            }
            """);
        await app.ReloadAsync();
        await CreateAsync(page, "Summer");
        await page.Locator("#project-add-chat").SelectOptionAsync(new SelectOptionValue { Label = "The boat" });
        await Assertions.Expect(page.Locator("#project-chats [data-chat]")).ToHaveCountAsync(1);
        await Assertions.Expect(page.Locator("#project-add-chat option")).ToHaveTextAsync(["Add a chat you have", "The garden"]);
        await Assertions.Expect(page.Locator("#project-add-chat")).ToHaveValueAsync("");
        await StoredAsync(page, 1);
        await app.ReloadAsync();
        await Assertions.Expect(page.Locator("#project-chats [data-chat='The boat']")).ToBeVisibleAsync(new() { Timeout = 60_000 });
        await GoAsync(page, "#/projects");
        await Assertions.Expect(page.Locator("[data-project=Summer]")).ToContainTextAsync("1 chat, 0 files");
        await page.Locator("[data-project=Summer] a").ClickAsync();
        await page.Locator("#project-chats [data-chat='The boat']").GetByRole(AriaRole.Button).ClickAsync();
        await Assertions.Expect(page.Locator("#project-chats [data-chat]")).ToHaveCountAsync(0);
        await StoredAsync(page, 0);
        await app.ReloadAsync();
        await Assertions.Expect(page.Locator("#project-add-chat option")).ToHaveCountAsync(3, new() { Timeout = 60_000 });
        app.AssertClean();
    }

    /// <summary>At temperature 0 the same words in give the same words out, so the answers show what the model was told.</summary>
    [Fact]
    public async Task What_it_remembers_is_told_in_its_chats_only()
    {
        const string Question = "Tell me about a dog";
        await using var app = await AppRig.OpenAsync(site, "projects");
        var page = app.Page;
        await Assertions.Expect(page.Locator("#projects")).ToHaveAttributeAsync("data-looked", "yes", new() { Timeout = 60_000 });
        async Task<string> AskAsync(bool agree = false) => await AnswerAsync(page, async () =>
        {
            await page.Locator("#composer").FillAsync(Question);
            await page.Locator("#composer").PressAsync("Enter");
            if (agree) await page.Locator("#agree").ClickAsync();
            else await Assertions.Expect(page.Locator(".message.user")).ToHaveCountAsync(1);
        });
        async Task BeginAsync()
        {
            await GoAsync(page, "#/projects");
            await page.Locator("[data-project=Boat] a").ClickAsync();
            await page.Locator("#project-chat").ClickAsync();
            await Assertions.Expect(page.Locator("#in-project")).ToBeVisibleAsync();
            await Assertions.Expect(page.Locator(".message")).ToHaveCountAsync(0);
        }
        await CreateAsync(page, "Boat");
        await Assertions.Expect(page.Locator("#project-learns")).ToBeCheckedAsync();
        await page.Locator("#project-chat").ClickAsync();
        await page.Locator("#model").SelectOptionAsync("tinystories:260k", new() { Timeout = 60_000 });
        await page.Locator("#chat-settings-button").ClickAsync();
        await page.Locator("#temperature").FillAsync("0");
        await page.Locator("#chat-settings-button").ClickAsync();
        var before = await AskAsync(agree: true);
        await page.Locator(".message.user .remember-button").ClickAsync();
        await Assertions.Expect(page.Locator("#noted")).ToContainTextAsync("Noted for later: The user said: " + Question);

        await BeginAsync();
        Assert.NotEqual(before, await AskAsync());
        await page.Locator(".sidebar .item[href='#/']").ClickAsync(); // a chat that belongs to no project
        await Assertions.Expect(page.Locator("#in-project")).ToHaveCountAsync(0);
        Assert.Equal(before, await AskAsync());
        await Assertions.Expect(page.Locator(".remember-button")).ToHaveCountAsync(0); // nobody would

        await GoAsync(page, "#/projects");
        await page.Locator("[data-project=Boat] a").ClickAsync();
        await app.ShotAsync("project-notes-switch");
        await page.Locator("#project-memory").ClickAsync();
        await Assertions.Expect(page.Locator("#memory h1")).ToHaveTextAsync("What Boat remembers");
        await Assertions.Expect(page.Locator("#memories [data-memory]")).ToHaveCountAsync(1);
        await app.ShotAsync("project-notes");
        await page.GetByRole(AriaRole.Button, new() { Name = "Forget: The user said: " + Question }).ClickAsync();
        await Assertions.Expect(page.Locator("#memory-empty")).ToBeVisibleAsync();
        await BeginAsync();
        Assert.Equal(before, await AskAsync());

        // A deleted project leaves no notes behind.
        await GoAsync(page, "#/projects");
        await page.Locator("[data-project=Boat] a").ClickAsync();
        await page.Locator("#project-memory").ClickAsync();
        await page.Locator("#memory-new").FillAsync("The user has a red boat.");
        await page.Locator("#memory-new").PressAsync("Enter");
        await Assertions.Expect(page.Locator("#memories [data-memory]")).ToHaveCountAsync(1);
        const string Notes = "async () => { let n = 0; for await (const name of (await (await navigator.storage.getDirectory()).getDirectoryHandle('memories', { create: true })).keys()) if (name.endsWith('.json')) n++; return n; }";
        Assert.Equal(1, await page.EvaluateAsync<int>(Notes));
        await page.GetByRole(AriaRole.Link, new() { Name = "Back to the project" }).ClickAsync();
        await page.Locator("#project-delete").ClickAsync();
        await page.Locator("#project-delete-agree").ClickAsync();
        for (var i = 0; await page.EvaluateAsync<int>(Notes) > 0; await Task.Delay(100)) Assert.True(++i < 50, "Its notes are still there.");
        app.AssertClean();
    }

    /// <summary>The model takes the notes, without being asked.</summary>
    [RealChipFact]
    public async Task A_real_model_notes_what_is_said_and_knows_it_in_the_next_chat_of_the_project()
    {
        await using var app = await AppRig.OpenOnDiskAsync(site);
        var page = app.Page;
        async Task<string> AskAsync(string question, bool agree = false)
        {
            await page.Locator("#composer").FillAsync(question);
            await page.Locator("#composer").PressAsync("Enter");
            if (agree) await page.Locator("#agree").ClickAsync();
            await VoiceTests.UntilAsync(app, "document.querySelectorAll('.message.assistant:not(.writing) .under').length === 1 || document.querySelector('#chat-error') !== null", 300_000);
            var answer = await page.Locator(".message.assistant .prose").Last.InnerTextAsync();
            output.WriteLine($"{question} \"{answer}\"");
            return answer;
        }
        await CreateAsync(page, "Boat");
        await page.Locator("#project-chat").ClickAsync();
        await page.Locator("#model").SelectOptionAsync("qwen3:0.6b-q8_0", new() { Timeout = 60_000 });
        if (await page.Locator("#think").GetAttributeAsync("aria-pressed") == "true") await page.Locator("#think").ClickAsync();
        await page.Locator("#chat-settings-button").ClickAsync();
        await page.Locator("#temperature").FillAsync("0");
        await page.Locator("#chat-settings-button").ClickAsync();
        await AskAsync("My boat is called Pelikan. It is red and has two masts.", agree: true);
        await Assertions.Expect(page.Locator("#noted")).ToContainTextAsync("Pelikan", new() { Timeout = 180_000 });
        output.WriteLine(await page.Locator("#noted").InnerTextAsync());
        await GoAsync(page, "#/projects");
        await page.Locator("[data-project=Boat] a").ClickAsync();
        await page.Locator("#project-chat").ClickAsync();
        Assert.Contains("Pelikan", await AskAsync("What is my boat called?"));
        await page.Locator(".sidebar .item[href='#/']").ClickAsync();
        Assert.DoesNotContain("Pelikan", await AskAsync("What is my boat called?"));
        app.AssertClean();
    }
}
