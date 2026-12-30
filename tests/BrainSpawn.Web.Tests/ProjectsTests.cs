using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Playwright;

namespace BrainSpawn.Web.Tests;

/// <summary>Chats about the same thing, with instructions and files that all of them know.</summary>
public class ProjectsTests(Site site) : IClassFixture<Site>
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
}
