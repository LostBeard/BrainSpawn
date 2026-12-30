using System.Text;
using Microsoft.Playwright;

namespace BrainSpawn.Web.Tests;

/// <summary>A temporary chat leaves nothing on the device, unless the user saves it after all.</summary>
public class TemporaryTests(Site site) : IClassFixture<Site>
{
    static readonly LocatorAssertionsToBeVisibleOptions Slow = new() { Timeout = 180_000 };

    /// <summary>The places where the browser has the words now: files of the site, its short storage and its databases. Models are not looked into.</summary>
    static Task<string[]> PlacesAsync(IPage page, string words) => page.EvaluateAsync<string[]>("""
        async words => {
            const found = [];
            const look = async (folder, path) => {
                for await (const [name, one] of folder.entries()) {
                    if (one.kind === 'directory') { await look(one, path + name + '/'); continue; }
                    const file = await one.getFile();
                    if (file.size < 2e6 && !name.includes('.gguf') && (name + await file.text()).includes(words)) found.push(path + name);
                }
            };
            await look(await navigator.storage.getDirectory(), '/');
            for (const store of [localStorage, sessionStorage]) for (const key of Object.keys(store)) if ((key + store.getItem(key)).includes(words)) found.push('storage ' + key);
            for (const { name } of await indexedDB.databases()) {
                const base = await new Promise((yes, no) => { const r = indexedDB.open(name); r.onsuccess = () => yes(r.result); r.onerror = () => no(r.error); });
                for (const store of base.objectStoreNames) {
                    const all = await new Promise((yes, no) => { const r = base.transaction(store).objectStore(store).getAll(); r.onsuccess = () => yes(r.result); r.onerror = () => no(r.error); });
                    if (JSON.stringify(all).includes(words)) found.push('database ' + name + '/' + store);
                }
                base.close();
            }
            return found;
        }
        """, words);

    static async Task AskAsync(IPage page, string text)
    {
        await page.Locator("#composer").FillAsync(text);
        await page.Locator("#composer").PressAsync("Enter");
        if (await page.Locator("#agree").IsVisibleAsync()) await page.Locator("#agree").ClickAsync();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task It_leaves_nothing_behind_unless_it_is_saved(bool phone)
    {
        await using var app = await AppRig.OpenAsync(site, "", phone ? ColorScheme.Light : ColorScheme.Dark, phone ? 360 : 1280, phone ? 740 : 860, phone);
        var (page, chats, again, temporary) = (app.Page, app.Page.Locator(".chats a"), app.Page.Locator("#again"), app.Page.Locator("#temporary"));
        await page.Locator("#model").SelectOptionAsync("tinystories:260k", new() { Timeout = 60_000 });
        await temporary.ClickAsync();
        await Assertions.Expect(temporary).ToHaveAttributeAsync("aria-pressed", "true");
        await Assertions.Expect(page.Locator("#temporary-note")).ToBeVisibleAsync();
        await app.ShotAsync("temporary-new-" + (phone ? "phone" : "desktop"));
        await temporary.ClickAsync();
        await Assertions.Expect(page.Locator("#temporary-note")).ToHaveCountAsync(0);
        await temporary.ClickAsync();

        await page.Locator("#add-files").SetInputFilesAsync(new FilePayload { Name = "secret.txt", MimeType = "text/plain", Buffer = Encoding.UTF8.GetBytes("The code is QUOKKA-1.") });
        await Assertions.Expect(page.Locator("[data-file]")).ToHaveCountAsync(1);
        await page.Locator("#composer").FillAsync("A story about QUOKKA-2");
        await page.Locator("#composer").PressAsync("Enter");
        await page.Locator("#agree").ClickAsync();
        await Assertions.Expect(again).ToBeVisibleAsync(Slow);
        await Assertions.Expect(page.Locator("#temporary-here")).ToContainTextAsync("It isn't saved");
        await Assertions.Expect(temporary).ToHaveCountAsync(0);
        await app.ShotAsync("temporary-asked-" + (phone ? "phone" : "desktop"));
        await Task.Delay(1000); // time to save what should not be saved
        Assert.Empty(await PlacesAsync(page, "QUOKKA"));
        await Assertions.Expect(chats).ToHaveCountAsync(0);

        // It is gone after a reload, and with a new chat.
        await app.ReloadAsync();
        await page.Locator("[data-looked=yes]").WaitForAsync();
        await Assertions.Expect(page.Locator(".message")).ToHaveCountAsync(0);
        await Assertions.Expect(temporary).ToHaveAttributeAsync("aria-pressed", "false"); // the next one is saved again, as every chat is
        Assert.Empty(await PlacesAsync(page, "QUOKKA"));

        // The user wants to keep one after all: with its file, and from then on.
        await temporary.ClickAsync();
        await page.Locator("#add-files").SetInputFilesAsync(new FilePayload { Name = "kept.txt", MimeType = "text/plain", Buffer = Encoding.UTF8.GetBytes("The code is WOMBAT-1.") });
        await Assertions.Expect(page.Locator("[data-file]")).ToHaveCountAsync(1);
        await AskAsync(page, "A story about WOMBAT-2");
        await Assertions.Expect(again).ToBeVisibleAsync(Slow);
        await page.Locator("#keep-chat").ClickAsync();
        await Assertions.Expect(page.Locator("#temporary-here")).ToHaveCountAsync(0);
        for (var i = 0; (await PlacesAsync(page, "WOMBAT-2")).Length == 0 || (await PlacesAsync(page, "WOMBAT-1")).Length == 0; await Task.Delay(100)) Assert.True(++i < 100, "It was not saved."); // so the search above can find something
        await app.ReloadAsync();
        await page.Locator("[data-looked=yes]").WaitForAsync();
        if (phone) await page.Locator(".topbar .only-small").ClickAsync();
        await chats.ClickAsync();
        await Assertions.Expect(page.Locator(".message.user")).ToContainTextAsync("WOMBAT-2");
        await Assertions.Expect(page.Locator("#temporary-here")).ToHaveCountAsync(0);
        app.AssertClean();
    }

    [Fact]
    public async Task The_quick_search_begins_one()
    {
        await using var app = await AppRig.OpenAsync(site, "models");
        var page = app.Page;
        await page.Locator(".shell").WaitForAsync();
        await page.Keyboard.PressAsync("Control+k");
        await page.Locator("#palette-box").FillAsync("temporary");
        await page.Locator("#palette [role=option]", new() { HasText = "New temporary chat" }).ClickAsync();
        await Assertions.Expect(page.Locator("#temporary")).ToHaveAttributeAsync("aria-pressed", "true");
        await page.Locator(".sidebar .item[href='#/']").First.ClickAsync(); // New chat: an ordinary one
        await Assertions.Expect(page.Locator("#temporary")).ToHaveAttributeAsync("aria-pressed", "false");
        app.AssertClean();
    }
}
