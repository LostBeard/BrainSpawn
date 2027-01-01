using System.Globalization;
using System.IO.Compression;
using System.Text;
using Microsoft.Playwright;

namespace BrainSpawn.Web.Tests;

/// <summary>Chats that the user had in other apps.</summary>
public class ImportTests(Site site) : IClassFixture<Site>
{
    static Task GoAsync(IPage page, string hash) => page.EvaluateAsync("h => { location.hash = h; }", hash);

    /// <summary>As ChatGPT writes it: a question with two answers, of which the first was shown last, and perhaps one more question.</summary>
    static string Bread(bool more) => $$$"""
        {"title":"Baking bread at home","update_time":1766000000,"conversation_id":"c-1","current_node":"{{{(more ? "a3" : "a1")}}}","mapping":{
          "r":{"message":null,"parent":null},
          "u1":{"message":{"author":{"role":"user"},"content":{"content_type":"text","parts":["How do I bake bread?"]}},"parent":"r"},
          "a1":{"message":{"author":{"role":"assistant"},"recipient":"all","content":{"content_type":"text","parts":["With **flour** and water."]},"metadata":{"model_slug":"gpt-5"}},"parent":"u1"},
          "a2":{"message":{"author":{"role":"assistant"},"recipient":"all","content":{"content_type":"text","parts":["In an oven."]},"metadata":{"model_slug":"gpt-5"}},"parent":"u1"}{{{(more ? """
          ,"u3":{"message":{"author":{"role":"user"},"content":{"content_type":"text","parts":["How hot?"]}},"parent":"a1"},
          "a3":{"message":{"author":{"role":"assistant"},"recipient":"all","content":{"content_type":"text","parts":["Very hot."]}},"parent":"u3"}
          """ : "")}}}}}
        """;

    static string Plain(int number) => $$$$"""{"title":"Chat number {{{{number}}}}","update_time":{{{{(1765000000 - number * 86400L).ToString(CultureInfo.InvariantCulture)}}}},"conversation_id":"n-{{{{number}}}}","current_node":"u","mapping":{"u":{"message":{"author":{"role":"user"},"content":{"content_type":"text","parts":["Hello {{{{number}}}}"]}},"parent":null}}}""";

    static FilePayload Export(params string[] chats)
    {
        using var file = new MemoryStream();
        using (var zip = new ZipArchive(file, ZipArchiveMode.Create, true))
            using (var entry = new StreamWriter(zip.CreateEntry("conversations.json").Open())) entry.Write($"[{string.Join(',', chats)}]");
        return new() { Name = "export.zip", MimeType = "application/zip", Buffer = file.ToArray() };
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Chats_of_another_app_go_on_here(bool phone)
    {
        await using var app = await AppRig.OpenAsync(site, "settings", phone ? ColorScheme.Light : ColorScheme.Dark, phone ? 360 : 1280, phone ? 740 : 860, phone);
        var (page, look) = (app.Page, phone ? "phone" : "desktop");
        var (file, plan, done) = (page.Locator("#import-file"), page.Locator("#import-plan"), page.Locator("#import-done"));
        async Task MenuAsync() { if (phone) await page.GetByRole(AriaRole.Button, new() { Name = "Menu" }).ClickAsync(); }
        await Assertions.Expect(file).ToBeAttachedAsync(new() { Timeout = 60_000 });

        await file.SetInputFilesAsync(Export(Bread(false), Plain(1)));
        await Assertions.Expect(plan).ToContainTextAsync("2 chats from ChatGPT");
        await page.Locator("#import").ScrollIntoViewIfNeededAsync();
        await app.ShotAsync("import-plan-" + look);
        await page.Locator("#import-take").ClickAsync();
        await Assertions.Expect(done).ToHaveTextAsync("2 chats imported. They're in your list of chats.");

        // the same file again changes nothing
        await file.SetInputFilesAsync(Export(Bread(false), Plain(1)));
        await Assertions.Expect(plan).ToContainTextAsync("All 2 chats from ChatGPT are here already.");
        await Assertions.Expect(page.Locator("#import-take")).ToHaveCountAsync(0);
        await page.Locator("#import-cancel").ClickAsync();

        // it went on over there
        await file.SetInputFilesAsync(Export(Bread(true), Plain(1)));
        await Assertions.Expect(plan).ToContainTextAsync("1 chat from ChatGPT");
        await Assertions.Expect(plan).ToContainTextAsync("1 chat is here already.");
        await page.Locator("#import-take").ClickAsync();
        await Assertions.Expect(done).ToHaveTextAsync("1 chat imported. It's in your list of chats.");

        await page.ReloadAsync(); // they are kept
        await MenuAsync();
        var chats = page.Locator("nav.chats .item a");
        await Assertions.Expect(chats).ToHaveCountAsync(2, new() { Timeout = 60_000 });
        await Assertions.Expect(chats.First).ToContainTextAsync("Baking bread at home");
        await chats.First.ClickAsync();
        await Assertions.Expect(page.Locator(".message.user")).ToHaveCountAsync(2);
        await Assertions.Expect(page.Locator(".transcript")).ToContainTextAsync("Very hot.");
        await Assertions.Expect(page.Locator(".transcript strong").First).ToHaveTextAsync("flour");
        await Assertions.Expect(page.Locator(".transcript .versions").First).ToContainTextAsync("1"); // both answers came along
        await app.ShotAsync("import-chat-" + look);

        // and it goes on here, under its own title
        await page.Locator("#model").SelectOptionAsync("tinystories:260k", new() { Timeout = 60_000 });
        await page.Locator("#composer").FillAsync("Once upon a time");
        await page.Locator("#send").ClickAsync();
        await page.Locator("#agree").ClickAsync();
        await Assertions.Expect(page.Locator("#again")).ToBeVisibleAsync(new() { Timeout = 120_000 });
        await Assertions.Expect(page.Locator(".message.user")).ToHaveCountAsync(3);
        await MenuAsync();
        await Assertions.Expect(chats.First).ToContainTextAsync("Baking bread at home");
        if (phone) await page.Keyboard.PressAsync("Escape");

        // what was written here isn't lost to an older copy
        await GoAsync(page, "#/settings");
        await file.SetInputFilesAsync(Export(Bread(true)));
        await Assertions.Expect(plan).ToContainTextAsync("The chat from ChatGPT is here already.");
        app.AssertClean();
    }

    [Fact]
    public async Task Of_many_chats_the_list_shows_the_newest_first()
    {
        await using var app = await AppRig.OpenAsync(site, "settings");
        var page = app.Page;
        await Assertions.Expect(page.Locator("#import-file")).ToBeAttachedAsync(new() { Timeout = 60_000 });
        await page.Locator("#import-file").SetInputFilesAsync(Export([.. Enumerable.Range(1, 130).Select(Plain)]));
        await Assertions.Expect(page.Locator("#import-plan")).ToContainTextAsync("130 chats from ChatGPT");
        await page.Locator("#import-take").ClickAsync();
        await Assertions.Expect(page.Locator("#import-done")).ToContainTextAsync("130 chats imported.", new() { Timeout = 60_000 });
        var chats = page.Locator("nav.chats .item a");
        await Assertions.Expect(chats).ToHaveCountAsync(100);
        await Assertions.Expect(chats.First).ToContainTextAsync("Chat number 1");
        await page.Locator("#more-chats").ScrollIntoViewIfNeededAsync();
        await app.ShotAsync("import-many");
        await page.Locator("#more-chats").ClickAsync();
        await Assertions.Expect(chats).ToHaveCountAsync(130);
        await Assertions.Expect(page.Locator("#more-chats")).ToHaveCountAsync(0);
        app.AssertClean();
    }

    [Fact]
    public async Task Something_else_is_refused()
    {
        await using var app = await AppRig.OpenAsync(site, "settings");
        var page = app.Page;
        await Assertions.Expect(page.Locator("#import-file")).ToBeAttachedAsync(new() { Timeout = 60_000 });
        foreach (var (text, why) in new[] { ("Hello", "This isn't an export that BrainSpawn can read. It reads those of ChatGPT, Claude and Open WebUI."), ("[]", "There are no chats in this file.") })
        {
            await page.Locator("#import-file").SetInputFilesAsync(new FilePayload { Name = "conversations.json", MimeType = "application/json", Buffer = Encoding.UTF8.GetBytes(text) });
            await Assertions.Expect(page.Locator("#import-problem")).ToHaveTextAsync(why);
            await Assertions.Expect(page.Locator("#import-plan")).ToHaveCountAsync(0);
        }
        app.AssertClean();
    }
}
