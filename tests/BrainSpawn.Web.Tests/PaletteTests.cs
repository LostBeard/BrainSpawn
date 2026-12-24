using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Playwright;

namespace BrainSpawn.Web.Tests;

/// <summary>The search over chats, pages and models, and the keys that work everywhere.</summary>
public class PaletteTests(Site site) : IClassFixture<Site>
{
    /// <summary>A page that takes long to draw still gets the cursor into the message box.</summary>
    [Fact]
    public async Task On_a_slow_device_the_keyboard_is_enough_too()
    {
        await using var app = await OpenWithChatsAsync(site);
        var (page, box, composer) = (app.Page, app.Page.Locator("#palette-box"), app.Page.Locator("#composer"));
        var processor = await app.Context.NewCDPSessionAsync(page);
        await page.Keyboard.PressAsync("Control+,");
        await Assertions.Expect(page).ToHaveURLAsync(new Regex("#/settings$"));
        await page.Keyboard.PressAsync("Control+k");
        await box.FillAsync("twinkle");
        await processor.SendAsync("Emulation.setCPUThrottlingRate", new() { ["rate"] = 20 });
        await box.PressAsync("Enter");
        await Assertions.Expect(page.Locator(".message.assistant")).ToContainTextAsync("Because of the air.", new() { Timeout = 60_000 });
        await Assertions.Expect(composer).ToBeFocusedAsync(new() { Timeout = 30_000 });
        app.AssertClean();
    }

    static async Task<AppRig> OpenWithChatsAsync(Site site, bool phone = false)
    {
        var app = await AppRig.OpenAsync(site, "", phone ? ColorScheme.Light : ColorScheme.Dark, phone ? 390 : 1280, phone ? 780 : 860, phone);
        object Chat(string id, string title, string answer) => new { id, title, updated = "2026-12-20T10:00:00Z", messages = new[] { new { role = "user", text = title }, new { role = "assistant", text = answer } } };
        await app.Page.EvaluateAsync("""
            async chats => {
                const folder = await (await navigator.storage.getDirectory()).getDirectoryHandle('chats', { create: true });
                for (const chat of JSON.parse(chats)) {
                    const file = await (await folder.getFileHandle(chat.id + '.json', { create: true })).createWritable();
                    await file.write(JSON.stringify(chat));
                    await file.close();
                }
            }
            """, JsonSerializer.Serialize(new[] { Chat("bread", "How do I bake bread?", "Mix flour and water. Then let the dough rest in a warm place for an hour, and knead it again before it goes into the oven."), Chat("stars", "Why do stars twinkle?", "Because of the air."),
                Chat("html", "A <b>bold</b> title", "Nothing.") }));
        await app.ReloadAsync();
        await Assertions.Expect(app.Page.Locator(".chats a")).ToHaveCountAsync(3);
        return app;
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task A_chat_is_found_by_what_was_said_in_it(bool phone)
    {
        await using var app = await OpenWithChatsAsync(site, phone);
        var page = app.Page;
        var (palette, box, rows) = (page.Locator("#palette"), page.Locator("#palette-box"), page.Locator("#palette [role=option]"));
        if (phone) await page.Locator(".topbar .only-small").ClickAsync();
        await page.Locator("#search-open").ClickAsync();
        await Assertions.Expect(palette).ToBeVisibleAsync();
        await Assertions.Expect(box).ToBeFocusedAsync();
        await app.ShotAsync(phone ? "palette-phone" : "palette-desktop");
        await box.FillAsync("DOUGH warm");
        await Assertions.Expect(rows).ToHaveCountAsync(1);
        await Assertions.Expect(rows).ToContainTextAsync("How do I bake bread?");
        await Assertions.Expect(rows).ToContainTextAsync("let the dough rest in a warm place");
        await app.ShotAsync(phone ? "palette-found-phone" : "palette-found-desktop");
        await rows.ClickAsync();
        await Assertions.Expect(palette).ToHaveCountAsync(0);
        await Assertions.Expect(page.Locator(".message.assistant")).ToContainTextAsync("Mix flour and water");
        if (phone) return;

        await page.Keyboard.PressAsync("Control+k");
        await box.FillAsync("bold");
        await Assertions.Expect(rows.First).ToContainTextAsync("A <b>bold</b> title");
        await box.FillAsync("nothing has these words");
        await Assertions.Expect(rows).ToHaveCountAsync(0);
        await Assertions.Expect(palette).ToContainTextAsync("Nothing found.");
        await box.PressAsync("Enter");
        await Assertions.Expect(palette).ToBeVisibleAsync();
        await page.Mouse.ClickAsync(20, 840); // beside it
        await Assertions.Expect(palette).ToHaveCountAsync(0);
    }

    /// <summary>Both keys in one go, before the browser says that the first one has closed it.</summary>
    [Fact]
    public async Task It_opens_again_right_after_a_command()
    {
        await using var app = await AppRig.OpenAsync(site);
        var page = app.Page;
        await page.Keyboard.PressAsync("Control+k");
        await page.Locator("#palette-box").FillAsync("light");
        await Assertions.Expect(page.Locator("#palette [aria-selected=true]")).ToContainTextAsync("Light colors");
        await page.EvaluateAsync("""
            () => {
                const press = (at, key, ctrlKey) => at.dispatchEvent(new KeyboardEvent('keydown', { key, ctrlKey, bubbles: true, cancelable: true }));
                press(document.querySelector('#palette-box'), 'Enter', false);
                press(document.body, 'k', true);
            }
            """);
        await Assertions.Expect(page.Locator("html")).ToHaveAttributeAsync("data-theme", "light");
        await page.WaitForTimeoutAsync(500);
        await Assertions.Expect(page.Locator("#palette")).ToBeVisibleAsync();
        await Assertions.Expect(page.Locator("#palette-box")).ToHaveValueAsync("");
        await Assertions.Expect(page.Locator("#palette-box")).ToBeFocusedAsync();
        app.AssertClean();
    }

    [Fact]
    public async Task The_keyboard_is_enough()
    {
        await using var app = await OpenWithChatsAsync(site);
        var page = app.Page;
        var (palette, box, chosen, composer) = (page.Locator("#palette"), page.Locator("#palette-box"), page.Locator("#palette [aria-selected=true]"), page.Locator("#composer"));
        await composer.FillAsync("Half a question");
        await composer.PressAsync("Control+k");
        await Assertions.Expect(box).ToBeFocusedAsync();
        await box.PressAsync("Escape");
        await Assertions.Expect(palette).ToHaveCountAsync(0);
        await Assertions.Expect(composer).ToBeFocusedAsync(); // back where it was
        await Assertions.Expect(composer).ToHaveValueAsync("Half a question");
        await composer.PressAsync("Control+k");
        await Assertions.Expect(palette).ToBeVisibleAsync();
        await box.PressAsync("Control+k");
        await Assertions.Expect(palette).ToHaveCountAsync(0);

        await page.Keyboard.PressAsync("Control+k");
        await Assertions.Expect(chosen).ToContainTextAsync("New chat");
        await box.PressAsync("ArrowUp"); // around the end
        await Assertions.Expect(chosen).ToContainTextAsync("Show or hide the sidebar");
        Assert.True(await chosen.EvaluateAsync<bool>("e => { const r = e.getBoundingClientRect(), l = e.parentElement.getBoundingClientRect(); return r.top >= l.top - 1 && r.bottom <= l.bottom + 1; }"), "The chosen row is out of sight.");
        await box.PressAsync("Enter");
        await Assertions.Expect(page.Locator("#sidebar")).ToBeHiddenAsync();
        await page.Keyboard.PressAsync("Control+b");
        await Assertions.Expect(page.Locator("#sidebar")).ToBeVisibleAsync();

        await page.Keyboard.PressAsync("Control+k");
        await box.FillAsync("light");
        await box.PressAsync("Enter");
        await Assertions.Expect(page.Locator("html")).ToHaveAttributeAsync("data-theme", "light");
        await page.Keyboard.PressAsync("Control+k");
        await box.FillAsync("models");
        await box.PressAsync("Enter");
        await Assertions.Expect(page).ToHaveURLAsync(new Regex("#/models$"));
        await page.Keyboard.PressAsync("Control+,");
        await Assertions.Expect(page).ToHaveURLAsync(new Regex("#/settings$"));

        await page.Keyboard.PressAsync("Control+k");
        await box.FillAsync("twinkle");
        await box.PressAsync("Enter");
        await Assertions.Expect(page.Locator(".message.assistant")).ToContainTextAsync("Because of the air.");
        await Assertions.Expect(composer).ToBeFocusedAsync();
        await page.Keyboard.PressAsync("Control+Shift+O");
        await Assertions.Expect(page.Locator(".message")).ToHaveCountAsync(0);
        await Assertions.Expect(composer).ToBeFocusedAsync();
    }
}
