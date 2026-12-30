using Microsoft.Playwright;

namespace BrainSpawn.Web.Tests;

/// <summary>Browsers that give the site no files: Safari before version 26, which lets a page only read them, and private windows of Safari and Firefox. Chats and assistants stay all the same.</summary>
public class StorageTests(Site site) : IClassFixture<Site>
{
    const string OldSafari = "delete FileSystemFileHandle.prototype.createWritable;";
    const string NoFiles = "StorageManager.prototype.getDirectory = () => Promise.reject(new DOMException('Security error', 'SecurityError'));";

    static Task GoAsync(IPage page, string hash) => page.EvaluateAsync("hash => location.hash = hash", hash);

    static async Task AddAsync(IPage page, string name)
    {
        await GoAsync(page, "#/assistants/new");
        await page.Locator("#assistant-name").FillAsync(name);
        await page.Locator("#assistant-save").ClickAsync();
        await Assertions.Expect(page.Locator($"[data-assistant={name}]")).ToBeVisibleAsync();
    }

    [Theory]
    [InlineData(OldSafari, "old", false)]
    [InlineData(NoFiles, "private", true)]
    public async Task What_the_user_makes_stays_without_files(string lack, string kind, bool phone)
    {
        await using var app = await AppRig.OpenAsync(site, "assistants", phone ? ColorScheme.Light : ColorScheme.Dark, phone ? 360 : 1280, phone ? 740 : 860, phone);
        await app.Context.AddInitScriptAsync($"if (localStorage.getItem('test.updated') === null) {{ {lack} }}");
        await app.Page.EvaluateAsync("localStorage.removeItem('brainspawn.texts')"); // the first start was one with files
        await app.ReloadAsync();
        var page = app.Page;
        await AddAsync(page, "Ann");
        await AddAsync(page, "Ben");
        await page.GetByRole(AriaRole.Link, new() { Name = "Edit Ann" }).ClickAsync();
        await page.Locator("#assistant-name").FillAsync("Zoë");
        await page.Locator("#assistant-save").ClickAsync();
        await Assertions.Expect(page.Locator("[data-assistant=Zoë]")).ToBeVisibleAsync();
        await app.ReloadAsync();
        await Assertions.Expect(page.Locator("[data-assistant=Zoë]")).ToBeVisibleAsync(new() { Timeout = 60_000 });
        await Assertions.Expect(page.Locator("[data-assistant=Ann]")).ToHaveCountAsync(0);
        await page.GetByRole(AriaRole.Link, new() { Name = "Edit Ben" }).ClickAsync();
        await page.Locator("#assistant-delete").ClickAsync();
        await page.Locator("#delete-agree").ClickAsync();
        await Assertions.Expect(page.Locator("[data-assistant=Zoë]")).ToBeVisibleAsync();

        // A model is a large file. Why it has no place here is said before anything is downloaded.
        await GoAsync(page, "#/");
        await page.Locator("#composer").FillAsync("Hello");
        await page.Locator("#send").ClickAsync();
        await Assertions.Expect(page.Locator("#consent")).ToContainTextAsync("This browser doesn't let websites save large files.", new() { Timeout = 30_000 });
        await app.ShotAsync("storage-none-" + kind);

        await app.ReloadAsync();
        await GoAsync(page, "#/assistants");
        await Assertions.Expect(page.Locator("[data-assistant=Zoë]")).ToBeVisibleAsync(new() { Timeout = 60_000 });
        await Assertions.Expect(page.Locator("[data-assistant=Ben]")).ToHaveCountAsync(0);
        if (lack != OldSafari) return;

        // Safari was updated, and can write files now. What the user has is still where it was.
        await page.EvaluateAsync("localStorage.setItem('test.updated', 'yes')");
        await app.ReloadAsync();
        await Assertions.Expect(page.Locator("[data-assistant=Zoë]")).ToBeVisibleAsync(new() { Timeout = 60_000 });
    }

    /// <summary>Recipes came later than the database: it gets their tables, and what was in it stays.</summary>
    [Fact]
    public async Task A_recipe_stays_without_files_in_a_database_from_before()
    {
        await using var app = await AppRig.OpenAsync(site, "models");
        var page = app.Page;
        await page.Locator(".shell").WaitForAsync();
        await page.EvaluateAsync("""
            () => new Promise((yes, no) => {
                const r = indexedDB.open('brainspawn', 2);
                r.onupgradeneeded = () => { for (const one of ['chats', 'documents', 'assistants', 'memories', 'tools', 'made', 'pictures']) r.result.createObjectStore(one); };
                r.onerror = () => no(r.error);
                r.onsuccess = () => { r.result.close(); yes(); };
            })
            """);
        await page.EvaluateAsync("localStorage.setItem('brainspawn.texts', 'table')"); // as an older Safari has chosen
        await app.ReloadAsync();
        await AddAsync(page, "Ann");
        await GoAsync(page, "#/recipes");
        await page.Locator("#recipe-ideas a", new() { HasText = "Start from scratch" }).ClickAsync();
        await page.Locator("#recipe-name").FillAsync("Capitals");
        await page.Locator("#recipe-name").PressAsync("Tab");
        await page.Locator("#recipe-files").SetInputFilesAsync(new FilePayload { Name = "capitals.csv", MimeType = "text/csv", Buffer = "Country,Capital\nNorway,Oslo\nPortugal,Lisbon\nPeru,Lima\n"u8.ToArray() });
        await Assertions.Expect(page.Locator("#recipe-file code")).ToHaveCountAsync(2);
        await Task.Delay(500);
        await app.ReloadAsync();
        await Assertions.Expect(page.Locator("#recipe-name")).ToHaveValueAsync("Capitals", new() { Timeout = 60_000 });
        await Assertions.Expect(page.Locator("#recipe-file code")).ToHaveCountAsync(2);
        await GoAsync(page, "#/assistants");
        await Assertions.Expect(page.Locator("[data-assistant=Ann]")).ToBeVisibleAsync();
        app.AssertClean();
    }

    /// <summary>While another tab saves, Chrome lists its own temporary files beside ours ("c1.json.crswap"), and most are gone before they can be opened. Nothing may wait for them. Here they are folders, which can never be opened as files.</summary>
    [Fact]
    public async Task What_is_not_ours_is_not_opened()
    {
        await using var app = await AppRig.OpenAsync(site, "assistants");
        var page = app.Page;
        await AddAsync(page, "Ann");
        await page.EvaluateAsync("""
            async () => {
                const folder = await (await navigator.storage.getDirectory()).getDirectoryHandle('assistants', { create: true });
                for (let i = 0; i < 30; i++) await folder.getDirectoryHandle(`c${i}.json.crswap`, { create: true });
            }
            """);
        await app.ReloadAsync();
        await Assertions.Expect(page.Locator("[data-assistant=Ann]")).ToBeVisibleAsync(new() { Timeout = 10_000 }); // each was tried 20 times, 50 ms apart
        app.AssertClean();
    }

    /// <summary>A browser that has files and once cannot open them must not get an empty second place: the user would believe that everything is lost.</summary>
    [Fact]
    public async Task Files_that_cannot_be_opened_once_are_not_given_up()
    {
        await using var app = await AppRig.OpenAsync(site, "assistants");
        var page = app.Page;
        await AddAsync(page, "Ann");
        await app.Context.AddInitScriptAsync($"if (localStorage.getItem('test.stumbles')) {{ {NoFiles} }}");
        await page.EvaluateAsync("localStorage.setItem('test.stumbles', 'yes')");
        await app.ReloadAsync();
        await Assertions.Expect(page.Locator("main [role=alert]").First).ToContainTextAsync("Restart the browser and try again.", new() { Timeout = 60_000 });
        await app.ShotAsync("storage-stumbles");
        await page.EvaluateAsync("localStorage.removeItem('test.stumbles')");
        await app.ReloadAsync();
        await Assertions.Expect(page.Locator("[data-assistant=Ann]")).ToBeVisibleAsync(new() { Timeout = 60_000 });
    }
}
