using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Playwright;

namespace BrainSpawn.Web.Tests;

/// <summary>Several assistants in one chat, with the real toy model. What each of them is told is tested without a browser, in GroupTalkTests.</summary>
public sealed class GroupTests(Site site) : IClassFixture<Site>
{
    const string Toy = "tinystories:260k";

    static async Task<AppRig> OpenAsync(Site site, bool phone, params string[] names)
    {
        var app = await AppRig.OpenAsync(site, "", phone ? ColorScheme.Light : ColorScheme.Dark, phone ? 360 : 1280, phone ? 740 : 860, phone);
        await app.Context.AddInitScriptAsync("""
            window.spoken = [];
            window.broken = [];
            const speak = speechSynthesis.speak;
            speechSynthesis.speak = function (words) { words.volume = 0; words.addEventListener('error', e => broken.push(e.error)); spoken.push(words.voice?.voiceURI); return speak.call(this, words); };
            """);
        var voices = await app.Page.EvaluateAsync<string[]>("speechSynthesis.getVoices().filter(v => v.localService).map(v => v.voiceURI)");
        await app.Page.EvaluateAsync("""
            async all => {
                const folder = await (await navigator.storage.getDirectory()).getDirectoryHandle('assistants', { create: true });
                for (const one of JSON.parse(all)) {
                    const file = await (await folder.getFileHandle(one.id + '.json', { create: true })).createWritable();
                    await file.write(JSON.stringify(one));
                    await file.close();
                }
            }
            """, JsonSerializer.Serialize(names.Select((name, i) => new
        {
            id = new string((char)('1' + i), 32), name, about = $"Number {i + 1}", color = i, model = Toy, choices = new { instructions = $"{name} likes the sea.", longestAnswer = 30 },
            readsAloud = voices.Length > 0, voice = voices.ElementAtOrDefault(i % Math.Max(1, voices.Length)),
        })));
        await app.ReloadAsync();
        return app;
    }

    static Task GoAsync(IPage page, string hash) => page.EvaluateAsync("hash => location.hash = hash", hash);

    static async Task AskAsync(IPage page, string text)
    {
        await page.Locator("#composer").FillAsync(text);
        await page.Locator("#composer").PressAsync("Enter");
    }

    /// <summary>Who has answered so far, once nobody answers any more.</summary>
    static async Task SpokeAsync(IPage page, params string[] names)
    {
        await Assertions.Expect(page.Locator(".message.assistant:not(.writing):not(#activity) .speaker strong")).ToHaveTextAsync(names, new() { Timeout = 120_000 });
        await Assertions.Expect(page.Locator("#again")).ToBeVisibleAsync();
        await Assertions.Expect(page.Locator("#send")).ToBeVisibleAsync();
    }

    static async Task BeginAsync(IPage page, params string[] names)
    {
        await GoAsync(page, "#/assistants");
        await page.Locator("#group-chat").ClickAsync();
        foreach (var name in names) await page.Locator("#group-members .tick", new() { HasText = name }).Locator("input").CheckAsync();
        await page.Locator("#group-done").ClickAsync();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task They_answer_one_after_the_other(bool phone)
    {
        await using var app = await OpenAsync(site, phone, "Ada", "Ben", "Cleo");
        var (page, look) = (app.Page, phone ? "-phone" : "");
        await GoAsync(page, "#/assistants");
        await page.Locator("#group-chat").ClickAsync();
        var (order, begin, members) = (page.Locator("#group-order"), page.Locator("#group-done"), page.Locator("#group-members .tick"));
        await Assertions.Expect(begin).ToBeDisabledAsync();
        await members.Filter(new() { HasText = "Ben" }).ClickAsync();
        await Assertions.Expect(order).ToHaveTextAsync("Ben and who else?");
        await Assertions.Expect(begin).ToBeDisabledAsync();
        await members.Filter(new() { HasText = "Ada" }).ClickAsync();
        await Assertions.Expect(order).ToHaveTextAsync("They answer in this order: Ben, Ada.");
        await page.Locator("#group-about").FillAsync("A trip to the sea");
        await app.ShotAsync("group-new" + look);
        await begin.ClickAsync();
        await Assertions.Expect(page.Locator("#group-welcome")).ToContainTextAsync("A trip to the sea");
        await Assertions.Expect(page.Locator(".topbar-title")).ToHaveTextAsync("Ben, Ada");
        await app.ShotAsync("group-empty" + look);

        await AskAsync(page, "Tell me about a dog");
        await page.Locator("#agree").ClickAsync(); // they share a model, so one question
        await SpokeAsync(page, "Ben", "Ada");
        await Assertions.Expect(page.Locator("#talk-on")).ToHaveTextAsync("Let them keep talking");
        await app.ShotAsync("group-chat" + look);
        if (OperatingSystem.IsWindows()) // each with its own voice, and nobody is interrupted
        {
            await page.WaitForFunctionAsync("new Set(spoken).size === 2 && !speechSynthesis.speaking && spoken.indexOf(spoken[spoken.length - 1]) > spoken.lastIndexOf(spoken[0])", null, new() { Timeout = 60_000 });
            Assert.Empty(await page.EvaluateAsync<string[]>("broken"));
        }

        await AskAsync(page, "Ada, and you?");
        await SpokeAsync(page, "Ben", "Ada", "Ada");
        await page.Locator("#talk-on").ClickAsync(); // on from the last one
        await SpokeAsync(page, "Ben", "Ada", "Ada", "Ben", "Ada");
        await page.GetByRole(AriaRole.Button, new() { Name = "Ask only Ben" }).ClickAsync();
        await Assertions.Expect(page.Locator("#composer")).ToHaveValueAsync("@Ben ");
        await page.Locator("#composer").PressSequentiallyAsync("And a cat?");
        await page.Locator("#send").ClickAsync();
        await SpokeAsync(page, "Ben", "Ada", "Ada", "Ben", "Ada", "Ben");
        app.AssertClean();
    }

    [Fact]
    public async Task A_round_can_be_stopped_repeated_and_asked_anew()
    {
        await using var app = await OpenAsync(site, false, "Ada", "Ben");
        var page = app.Page;
        await BeginAsync(page, "Ada", "Ben");
        await AskAsync(page, "Tell me about a dog");
        await page.Locator("#agree").ClickAsync();
        await page.StopAsync(10);
        await SpokeAsync(page, "Ada"); // and nobody goes on by themselves
        await Assertions.Expect(page.Locator("#talk-on")).ToHaveTextAsync("Go on with Ben");
        await page.Locator("#talk-on").ClickAsync();
        await SpokeAsync(page, "Ada", "Ben");

        await page.Locator("#again").ClickAsync(); // only the last one, and as that one
        await Assertions.Expect(page.Locator(".versions")).ToHaveTextAsync("2 / 2", new() { Timeout = 90_000 });
        await SpokeAsync(page, "Ada", "Ben");
        await page.Locator(".message.user").HoverAsync();
        await page.Locator(".edit-button").ClickAsync();
        await page.Locator("#edit-box").FillAsync("Ben, tell me about a cat");
        await page.Locator("#edit-send").ClickAsync();
        await SpokeAsync(page, "Ben");
        await page.GetByRole(AriaRole.Button, new() { Name = "Earlier version" }).First.ClickAsync();
        await SpokeAsync(page, "Ada", "Ben");
        app.AssertClean();
    }

    [Fact]
    public async Task Others_come_in_and_leave_and_the_chat_stays()
    {
        await using var app = await OpenAsync(site, false, "Ada", "Ben", "Cleo");
        var page = app.Page;
        await BeginAsync(page, "Ada", "Ben");
        await AskAsync(page, "Tell me about a dog");
        await page.Locator("#agree").ClickAsync();
        await SpokeAsync(page, "Ada", "Ben");
        await page.Locator("#chat-settings-button").ClickAsync();
        await page.Locator("#group-members .tick", new() { HasText = "Cleo" }).ClickAsync();
        await app.ShotAsync("group-change");
        await page.Locator("#group-done").ClickAsync();
        await Assertions.Expect(page.Locator(".topbar-title")).ToHaveTextAsync("Ada, Ben, Cleo");

        Assert.True(await page.EvaluateAsync<bool>("""
            async () => { // written to the disk
                const chats = await (await navigator.storage.getDirectory()).getDirectoryHandle('chats');
                for (let i = 0; i < 100; i++) {
                    try { for await (const file of chats.values()) if (JSON.parse(await (await file.getFile()).text() || '{}').group?.members.length === 3) return true; }
                    catch (e) { if (e.name !== 'NotReadableError' && e.name !== 'NotFoundError') throw e; } // the app was just writing it
                    await new Promise(done => setTimeout(done, 100));
                }
                return false;
            }
            """), "The group was not saved.");
        await app.ReloadAsync();
        await Assertions.Expect(page.Locator(".chats .avatar")).ToHaveCountAsync(3);
        await page.Locator(".chats a").ClickAsync();
        await SpokeAsync(page, "Ada", "Ben");
        await AskAsync(page, "And a cat?");
        await SpokeAsync(page, "Ada", "Ben", "Ada", "Ben", "Cleo");

        await GoAsync(page, "#/assistants/" + new string('1', 32));
        await page.Locator("#assistant-delete").ClickAsync();
        await page.Locator("#delete-agree").ClickAsync();
        await page.Locator(".chats a").ClickAsync();
        await SpokeAsync(page, "Ada", "Ben", "Ada", "Ben", "Cleo"); // what Ada said is still Ada's
        await Assertions.Expect(page.Locator(".topbar-title")).ToHaveTextAsync("Ben, Cleo");
        await AskAsync(page, "And a bird?");
        await SpokeAsync(page, "Ada", "Ben", "Ada", "Ben", "Cleo", "Ben", "Cleo");
        var file = await page.RunAndWaitForDownloadAsync(() => page.GetByRole(AriaRole.Button, new() { NameRegex = new("^Save the chat") }).ClickAsync());
        var saved = await File.ReadAllTextAsync((await file.PathAsync())!);
        Assert.Equal(["You", "Ada", "Ben", "You", "Ada", "Ben", "Cleo", "You", "Ben", "Cleo"], Regex.Matches(saved, "^## (.+?)\r?$", RegexOptions.Multiline).Select(m => m.Groups[1].Value));
        app.AssertClean();
    }

    [Fact]
    public async Task One_alone_makes_no_group()
    {
        await using var app = await OpenAsync(site, false, "Ada");
        await GoAsync(app.Page, "#/assistants");
        await Assertions.Expect(app.Page.Locator(".person")).ToHaveCountAsync(1);
        await Assertions.Expect(app.Page.Locator("#group-chat")).ToHaveCountAsync(0);
        await GoAsync(app.Page, "#/assistants/group");
        await Assertions.Expect(app.Page.Locator("#too-few")).ToContainTextAsync("You have one so far.");
        app.AssertClean();
    }
}
