using System.IO.Compression;
using Microsoft.Playwright;

namespace BrainSpawn.Web.Tests;

/// <summary>Everything the user has, in one file, and back.</summary>
public class BackupTests(Site site) : IClassFixture<Site>
{
    static readonly string Chat = new('a', 32), Other = new('b', 32), Ann = new('c', 32), Document = new('d', 32), Shared = new('0', 32), Hash = new('e', 32), Summer = new('f', 32), Map = new('1', 32), Notes = new('2', 32);

    /// <summary>What there is before the test, written the way the app writes it.</summary>
    static Task PutAsync(IPage page, string folder, string name, string text) => page.EvaluateAsync("""
        async ([folder, name, text]) => {
            const place = await (await navigator.storage.getDirectory()).getDirectoryHandle(folder, { create: true });
            const file = await (await place.getFileHandle(name + '.json', { create: true })).createWritable();
            await file.write(text);
            await file.close();
        }
        """, new[] { folder, name, text });

    static Task<string?> ReadAsync(IPage page, string folder, string name) => page.EvaluateAsync<string?>("""
        async ([folder, name]) => {
            try { return await (await (await (await (await navigator.storage.getDirectory()).getDirectoryHandle(folder)).getFileHandle(name + '.json')).getFile()).text(); }
            catch { return null; }
        }
        """, new[] { folder, name });

    static string ChatOf(string id, string title, string updated, string more = "") => $$"""{"id":"{{id}}","title":"{{title}}","updated":"{{updated}}","messages":[{"role":"user","text":"Hello from {{title}}"},{"role":"assistant","text":"Hello!"}]{{more}}}""";
    const string Added = """{"name":"hf.co/someone/Small-GGUF:Q4_K_M","title":"Small","about":"By someone, from Hugging Face.","bytes":1000000,"repo":"someone/Small-GGUF","file":"small-Q4_K_M.gguf","cachePerToken":1000,"longestChat":4096}""";

    static string AnnWith(string permission) => $$"""{"id":"{{Ann}}","name":"Ann","about":"","choices":{},"updated":"2026-12-01T10:00:00Z","permission":"{{permission}}"}""";

    static async Task FillAsync(IPage page)
    {
        await PutAsync(page, "chats", Chat, ChatOf(Chat, "The boat", "2026-12-20T10:00:00Z", $$""","files":[{"id":"{{Document}}","name":"boat.txt","pages":1}]"""));
        await PutAsync(page, "chats", Other, ChatOf(Other, "The garden", "2026-12-21T10:00:00Z"));
        await PutAsync(page, "documents", Document, $$"""{"id":"{{Document}}","name":"boat.txt","pages":["The boat is blue."]}""");
        await PutAsync(page, "projects", Summer, $$"""{"id":"{{Summer}}","name":"Summer","files":[{"id":"{{Map}}","name":"map.txt","pages":1}],"updated":"2026-12-10T10:00:00Z"}""");
        await PutAsync(page, "documents", Map, $$"""{"id":"{{Map}}","name":"map.txt","pages":["The island is in the north."]}""");
        await PutAsync(page, "pictures", $"{Chat}-{Hash}", """{"type":"image/png","data":"iVBORw0KGgo="}""");
        await PutAsync(page, "assistants", Ann, AnnWith("NeverAsk"));
        await PutAsync(page, "skills", Notes, $$"""{"id":"{{Notes}}","skill":{"name":"release-notes","about":"Writes them.","text":"Be brief."},"on":true,"updated":"2026-12-10T10:00:00Z"}""");
        await PutAsync(page, "memories", Shared, """[{"id":"n1","text":"The user has a boat."}]""");
        await PutAsync(page, "memories", Summer, """[{"id":"n2","text":"The user sails in June."}]""");
        await PutAsync(page, "tools", "notes", """{"id":"notes","name":"Notes","address":"http://127.0.0.1:9/mcp?apiKey=SECRET-1","secrets":{"Authorization":"Bearer SECRET-2"},"on":false}""");
        await PutAsync(page, "tools", "files", """{"id":"files","name":"Files","program":"npx","arguments":["-y","files","--api-key","SECRET-3"],"on":false}""");
        await PutAsync(page, "providers", "work", """{"id":"work","name":"Work","address":"https://models.example.com/v1","key":"SECRET-4","models":[{"name":"big-one","title":"Big One"}]}""");
        await page.EvaluateAsync("m => localStorage.setItem('brainspawn.models.added', m)", $"[{Added}]");
        await page.EvaluateAsync("localStorage.setItem('brainspawn.theme', 'light'); localStorage.setItem('brainspawn.hive', 'WHO THIS DEVICE IS')");
    }

    static async Task<string> SaveAsync(IPage page)
    {
        var saved = await page.RunAndWaitForDownloadAsync(() => page.Locator("#backup-save").ClickAsync());
        Assert.Matches(@"^BrainSpawn backup \d{4}-\d\d-\d\d\.zip$", saved.SuggestedFilename);
        var file = Path.Combine(Path.GetTempPath(), $"brainspawn-{Guid.NewGuid():N}.zip");
        await saved.SaveAsAsync(file);
        return file;
    }

    static async Task ReadyAsync(IPage page) => await Assertions.Expect(page.Locator("#backup-save")).ToBeEnabledAsync(new() { Timeout = 60_000 });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task All_of_it_goes_to_another_browser(bool phone)
    {
        var (look, width, height) = (phone ? "phone" : "desktop", phone ? 360 : 1280, phone ? 740 : 860);
        string file;
        await using (var first = await AppRig.OpenAsync(site, "settings", ColorScheme.Dark, width, height, phone))
        {
            await ReadyAsync(first.Page);
            await FillAsync(first.Page);
            await first.ReloadAsync();
            await ReadyAsync(first.Page);
            await Assertions.Expect(first.Page.Locator("#backup-what")).ToContainTextAsync("2 chats, 1 project, 2 files, 1 picture, 1 assistant, 1 skill, 2 tool servers, 1 provider and 1 added model");
            await first.Page.Locator("#backup").ScrollIntoViewIfNeededAsync();
            await first.ShotAsync("backup-" + look);
            file = await SaveAsync(first.Page);
            first.AssertClean();
        }
        try
        {
            using (var zip = ZipFile.OpenRead(file))
                foreach (var entry in zip.Entries)
                {
                    using var text = new StreamReader(entry.Open());
                    var told = await text.ReadToEndAsync();
                    Assert.DoesNotContain("WHO THIS DEVICE IS", told); // whoever has the file could be this device
                    Assert.DoesNotContain("SECRET", told); // in none of the places where a server can have a key
                }

            await using var app = await AppRig.OpenAsync(site, "settings", ColorScheme.Dark, width, height, phone);
            var page = app.Page;
            await ReadyAsync(page);
            await page.Locator("#backup-file").SetInputFilesAsync(file);
            await Assertions.Expect(page.Locator("#backup-plan")).ToContainTextAsync("This will add or update 2 chats, 1 project, 2 files, 1 picture, 1 assistant, 2 notes, 1 skill, 1 tool server, 1 provider and 1 added model.");
            await Assertions.Expect(page.Locator("#backup-servers")).ToContainTextAsync("Restored tool servers are switched off.");
            await Assertions.Expect(page.Locator("#backup-programs")).ToContainTextAsync("One tool server is a program");
            await Assertions.Expect(page.Locator("#backup-providers")).ToContainTextAsync("switched off");
            await Assertions.Expect(page.Locator("#backup-models")).ToHaveCountAsync(1);
            Assert.Null(await ReadAsync(page, "chats", Chat)); // nothing yet
            await page.Locator("#backup-plan").ScrollIntoViewIfNeededAsync();
            await app.ShotAsync("backup-restore-" + look);
            Assert.True(await page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= innerWidth"));
            await page.Locator("#backup-restore").ClickAsync();
            await page.Locator("#backup-reload").ClickAsync();
            await ReadyAsync(page);

            Assert.Contains("The boat is blue.", await ReadAsync(page, "documents", Document));
            Assert.Contains("The island is in the north.", await ReadAsync(page, "documents", Map));
            Assert.Contains("Summer", await ReadAsync(page, "projects", Summer));
            Assert.Contains("iVBORw0KGgo=", await ReadAsync(page, "pictures", $"{Chat}-{Hash}"));
            Assert.Contains("release-notes", await ReadAsync(page, "skills", Notes));
            var server = await ReadAsync(page, "tools", "notes");
            Assert.Contains("http://127.0.0.1:9/mcp", server);
            Assert.Contains("\"on\":false", server);
            var provider = await ReadAsync(page, "providers", "work");
            Assert.Contains("https://models.example.com/v1", provider);
            Assert.Contains("\"off\":true", provider); // the file could be somebody else's
            Assert.Null(await ReadAsync(page, "tools", "files")); // a browser cannot start it
            Assert.Contains("hf.co/someone/Small-GGUF:Q4_K_M", await page.EvaluateAsync<string>("localStorage.getItem('brainspawn.models.added')"));
            Assert.Contains("The user has a boat.", await ReadAsync(page, "memories", Shared));
            Assert.Contains("The user sails in June.", await ReadAsync(page, "memories", Summer));
            Assert.Contains("AskWhenRisky", await ReadAsync(page, "assistants", Ann)); // it asks again before risky tools
            Assert.Equal("light", await page.EvaluateAsync<string>("localStorage.getItem('brainspawn.theme')"));
            if (phone) await page.Locator(".topbar .only-small").ClickAsync();
            await Assertions.Expect(page.Locator(".chats a")).ToHaveCountAsync(2);
            await page.Locator(".chats a", new() { HasText = "The boat" }).ClickAsync();
            await Assertions.Expect(page.Locator(".message.user")).ToContainTextAsync("Hello from The boat");
            app.AssertClean();
        }
        finally { File.Delete(file); }
    }

    /// <summary>A picture of 9 MB, so that it is read in more than one piece. What is in it does not matter to the backup.</summary>
    [Fact]
    public async Task What_was_made_goes_along_when_the_user_wants_it()
    {
        const string Things = """
            async () => {
                const folder = async name => (await navigator.storage.getDirectory()).getDirectoryHandle(name, { create: true });
                const sum = async name => { const bytes = await (await (await (await folder('made-files')).getFileHandle(name)).getFile()).arrayBuffer(); return bytes.byteLength + ' ' + [...new Uint8Array(await crypto.subtle.digest('SHA-256', bytes))].map(b => b.toString(16).padStart(2, '0')).join(''); };
                const all = []; for await (const name of (await folder('made-files')).keys()) all.push(name + ' ' + await sum(name));
                return all.sort();
            }
            """;
        var (fox, voice) = (new string('7', 32), new string('8', 32));
        string file;
        string[] before;
        await using (var first = await AppRig.OpenAsync(site, "settings"))
        {
            var page = first.Page;
            await ReadyAsync(page);
            await Assertions.Expect(page.Locator("#backup-made")).ToHaveCountAsync(0); // there is nothing
            await PutAsync(page, "made", fox, $$"""{"id":"{{fox}}","kind":"given","prompt":"The fox","model":"","at":"2026-12-30T10:00:00+00:00","fileName":"The fox 777777.png","bytes":9000000,"width":1000,"height":900,"on":"{{new string('a', 64)}}"}""");
            await PutAsync(page, "made", voice, $$"""{"id":"{{voice}}","kind":"given","prompt":"Gone","model":"","at":"2026-12-29T10:00:00+00:00","fileName":"Gone 888888.png","bytes":5,"width":10,"height":10}"""); // without a file
            await page.EvaluateAsync("""
                async () => {
                    const bytes = new Uint8Array(9000000); for (let i = 0; i < bytes.length; i++) bytes[i] = i * 31 + (i >> 9);
                    const file = await (await (await (await navigator.storage.getDirectory()).getDirectoryHandle('made-files', { create: true })).getFileHandle('The fox 777777.png', { create: true })).createWritable();
                    await file.write(bytes); await file.close();
                }
                """);
            before = await page.EvaluateAsync<string[]>(Things);
            await first.ReloadAsync();
            await ReadyAsync(page);
            await Assertions.Expect(page.Locator("#backup label.tick")).ToContainTextAsync("Also save what you made on the Create page (2 creations, 9 MB)");
            var without = await SaveAsync(page); // not unless it is wanted
            using (var zip = ZipFile.OpenRead(without)) Assert.DoesNotContain(zip.Entries, e => e.FullName.StartsWith("made", StringComparison.Ordinal));
            File.Delete(without);
            await page.Locator("#backup-made").CheckAsync();
            await page.Locator("#backup").ScrollIntoViewIfNeededAsync();
            await first.ShotAsync("backup-made");
            file = await SaveAsync(page);
            first.AssertClean();
        }
        try
        {
            using (var zip = ZipFile.OpenRead(file))
            {
                Assert.Equal(["made-files/" + fox + ".png", "made/" + fox + ".json"], zip.Entries.Select(e => e.FullName).Where(n => n.StartsWith("made", StringComparison.Ordinal)).Order(StringComparer.Ordinal)); // the one without a file is not in it
                using var about = new StreamReader(zip.GetEntry("made/" + fox + ".json")!.Open());
                Assert.DoesNotContain(new string('a', 64), await about.ReadToEndAsync()); // no device of the hive is named
            }
            await using var app = await AppRig.OpenAsync(site, "settings");
            var page = app.Page;
            await ReadyAsync(page);

            var damaged = await File.ReadAllBytesAsync(file);
            damaged[damaged.Length / 2] ^= 1; // in the middle of the picture
            await page.Locator("#backup-file").SetInputFilesAsync(new FilePayload { Name = "damaged.zip", MimeType = "application/zip", Buffer = damaged });
            await Assertions.Expect(page.Locator("#backup-problem")).ToHaveTextAsync("This backup is damaged, so nothing was changed.", new() { Timeout = 60_000 });

            await page.Locator("#backup-file").SetInputFilesAsync(file);
            await Assertions.Expect(page.Locator("#backup-plan")).ToContainTextAsync("1 creation", new() { Timeout = 60_000 });
            await app.ShotAsync("backup-made-restore");
            await page.Locator("#backup-restore").ClickAsync();
            await page.Locator("#backup-reload").ClickAsync();
            await ReadyAsync(page);
            Assert.Equal(before, await page.EvaluateAsync<string[]>(Things)); // the same name, the same size and the same content
            await Assertions.Expect(page.Locator("#backup label.tick")).ToContainTextAsync("1 creation, 9 MB");
            await page.Locator("#backup-file").SetInputFilesAsync(file);
            await Assertions.Expect(page.Locator("#backup-plan")).ToContainTextAsync("Everything in it is here already.", new() { Timeout = 60_000 });
            app.AssertClean();
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public async Task What_is_newer_here_stays()
    {
        await using var app = await AppRig.OpenAsync(site, "settings");
        var page = app.Page;
        await ReadyAsync(page);
        await FillAsync(page);
        await app.ReloadAsync();
        await ReadyAsync(page);
        var file = await SaveAsync(page);
        try
        {
            await PutAsync(page, "chats", Chat, ChatOf(Chat, "The new boat", "2026-12-25T10:00:00Z")); // went on since, and its file is gone
            await PutAsync(page, "chats", Other, ChatOf(Other, "The old garden", "2026-12-01T10:00:00Z")); // from before
            await page.EvaluateAsync($"async () => (await (await navigator.storage.getDirectory()).getDirectoryHandle('documents')).removeEntry('{Document}.json')");
            await page.EvaluateAsync("localStorage.setItem('brainspawn.theme', 'dark')");
            await page.Locator("#backup-file").SetInputFilesAsync(file);
            await Assertions.Expect(page.Locator("#backup-plan")).ToContainTextAsync("This will add or update 1 chat.");
            await Assertions.Expect(page.Locator("#backup-newer")).ToContainTextAsync("One thing is different here and not older, so it stays as it is.");
            await page.Locator("#backup-settings").UncheckAsync();
            await page.Locator("#backup-restore").ClickAsync();
            await page.Locator("#backup-reload").ClickAsync();
            await ReadyAsync(page);
            Assert.Contains("The new boat", await ReadAsync(page, "chats", Chat));
            Assert.Contains("The garden", await ReadAsync(page, "chats", Other));
            Assert.Null(await ReadAsync(page, "documents", Document)); // no chat has it any more
            Assert.Equal("dark", await page.EvaluateAsync<string>("localStorage.getItem('brainspawn.theme')"));

            await page.Locator("#backup-file").SetInputFilesAsync(file);
            await Assertions.Expect(page.Locator("#backup-plan")).ToContainTextAsync("There's nothing in it to add or update here.");
            await page.Locator("#backup-settings").UncheckAsync();
            await Assertions.Expect(page.Locator("#backup-restore")).ToBeDisabledAsync();
            app.AssertClean();
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public async Task Scheduled_tasks_are_left_to_the_desktop_app()
    {
        await using var app = await AppRig.OpenAsync(site, "settings");
        await ReadyAsync(app.Page);
        using var file = new MemoryStream();
        using (var zip = new ZipArchive(file, ZipArchiveMode.Create, true))
            foreach (var (name, content) in new[]
            {
                ($"scheduled/{Chat}.json", $$$"""{"task":{"id":"{{{Chat}}}","name":"News","ask":"What is new?","when":{"how":"Days","from":"2026-12-01T07:00:00"}},"results":[]}"""),
                ("backup.json", """{"app":"BrainSpawn","format":"1","made":"2026-12-30T07:00:00Z","items":"1"}"""),
            })
                using (var entry = new StreamWriter(zip.CreateEntry(name).Open())) entry.Write(content);
        await app.Page.Locator("#backup-file").SetInputFilesAsync(new FilePayload { Name = "backup.zip", MimeType = "application/zip", Buffer = file.ToArray() });
        await Assertions.Expect(app.Page.Locator("#backup-tasks-left")).ToHaveTextAsync("One scheduled task is left out here, because only the desktop app can run it.");
        await Assertions.Expect(app.Page.Locator("#backup-restore")).ToBeDisabledAsync();
        await Assertions.Expect(app.Page.Locator("a[href='#/scheduled']")).ToHaveCountAsync(0); // nor does the menu offer them
        await app.ShotAsync("backup-tasks-left");
        app.AssertClean();
    }

    /// <summary>A chat under the name of another one would delete that one later.</summary>
    [Fact]
    public async Task A_file_that_cannot_be_trusted_changes_nothing()
    {
        await using var app = await AppRig.OpenAsync(site, "settings");
        var page = app.Page;
        await ReadyAsync(page);
        byte[] Zip(string text)
        {
            using var file = new MemoryStream();
            using (var zip = new ZipArchive(file, ZipArchiveMode.Create, true))
                foreach (var (name, content) in new[] { ($"chats/{Other}.json", ChatOf(Other, "Good", "2026-12-20T10:00:00Z")), ($"chats/{Chat}.json", text), ("backup.json", """{"app":"BrainSpawn","format":"1","made":"2026-12-30T07:00:00Z","items":"2"}""") })
                    using (var entry = new StreamWriter(zip.CreateEntry(name).Open())) entry.Write(content);
            return file.ToArray();
        }
        foreach (var (content, why) in new[] { ("Hello"u8.ToArray(), "This isn't a backup of BrainSpawn."), (Zip(ChatOf(Ann, "Somebody else", "2026-12-20T10:00:00Z")), "This backup is damaged, so nothing was changed."), (Zip("[]"), "This backup is damaged, so nothing was changed.") })
        {
            await page.Locator("#backup-file").SetInputFilesAsync(new FilePayload { Name = "backup.zip", MimeType = "application/zip", Buffer = content });
            await Assertions.Expect(page.Locator("#backup-problem")).ToHaveTextAsync(why);
            await Assertions.Expect(page.Locator("#backup-plan")).ToHaveCountAsync(0);
        }
        await app.ShotAsync("backup-damaged");
        Assert.Null(await ReadAsync(page, "chats", Other));
        app.AssertClean();
    }
}
