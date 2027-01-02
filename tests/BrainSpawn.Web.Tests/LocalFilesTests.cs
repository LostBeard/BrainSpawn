using Microsoft.Playwright;

namespace BrainSpawn.Web.Tests;

/// <summary>
/// Models from the user's own folder. The browser's dialog is a window of the system, which no test without a screen can answer, so a folder in the browser's own storage takes its place: the same kind of
/// handle with real files in it. The real dialog, and the question after a restart, were tried by hand (scratch/local-model.mjs, 2027-01-02).
/// </summary>
public sealed class LocalFilesTests(Site site) : IClassFixture<Site>
{
    const string Folder = """
        window.showDirectoryPicker = async () => (await navigator.storage.getDirectory()).getDirectoryHandle('my models', { create: true });
        """;

    const string Fill = """
        async () => {
            const folder = await (await navigator.storage.getDirectory()).getDirectoryHandle('my models', { create: true });
            const write = async (place, name, bytes) => { const file = await (await place.getFileHandle(name, { create: true })).createWritable(); await file.write(bytes); await file.close(); };
            const model = await (await fetch('https://huggingface.co/ggml-org/models/resolve/main/tinyllamas/stories260K.gguf')).arrayBuffer();
            await write(await folder.getDirectoryHandle('Small', { create: true }), 'My-Stories-F32.gguf', model);
            await write(folder, 'Broken-Q8_0.gguf', model.slice(0, 3000));
            await write(folder, 'Lonely-Q8_0-00001-of-00002.gguf', model);
            await write(folder, 'notes.txt', 'nothing');
        }
        """;

    [Fact]
    public async Task A_model_in_the_users_folder_answers_and_removing_it_leaves_the_file()
    {
        await using var app = await AppRig.OpenOnDiskAsync(site); // in a private window Chromium 153 crashes when a kept handle is read; Chrome 159 and Edge 159 do not
        await app.Context.AddInitScriptAsync(Folder);
        await app.Page.GotoAsync(site.Url + "#/models");
        await app.ReloadAsync();
        var page = app.Page;
        await page.EvaluateAsync(Fill);
        List<string> asked = [];
        page.Request += (_, r) => { lock (asked) asked.Add(r.Url); };

        await page.Locator("#choose-folder").ClickAsync();
        await Assertions.Expect(page.Locator("#local-told")).ToHaveTextAsync("Added My-Stories-F32. These can't be used:", new() { Timeout = 60_000 });
        await Assertions.Expect(page.Locator("#local-left li")).ToHaveCountAsync(2);
        await Assertions.Expect(page.Locator("#local-left")).ToContainTextAsync("Broken-Q8_0: This file is damaged or isn't a model.");
        await Assertions.Expect(page.Locator("#local-left")).ToContainTextAsync("Lonely-Q8_0: Some of its 2 files are missing.");
        var row = page.Locator("#added-models [data-model]");
        await Assertions.Expect(row).ToHaveCountAsync(1);
        await Assertions.Expect(row).ToContainTextAsync("In your folder \"my models\".");
        await app.ShotAsync("local-files");

        await row.GetByRole(AriaRole.Button, new() { Name = "Use", Exact = true }).ClickAsync();
        await page.GotoAsync(site.Url + "#/");
        await Assertions.Expect(page.Locator("#model option:checked")).ToHaveTextAsync("My-Stories-F32", new() { Timeout = 60_000 });
        await page.Locator("#composer").FillAsync("Once upon a time");
        await page.Locator("#send").ClickAsync();
        await Assertions.Expect(page.Locator(".message.assistant .prose")).ToHaveTextAsync(new System.Text.RegularExpressions.Regex(".{40}"), new() { Timeout = 120_000 });
        await page.Locator("#stop").ClickAsync(); // it may write 2,048 tokens, and this chip is an imitation
        await Assertions.Expect(page.Locator("#stop")).ToHaveCountAsync(0, new() { Timeout = 30_000 });

        await page.GotoAsync(site.Url + "#/models");
        await row.GetByRole(AriaRole.Button, new() { Name = "Remove My-Stories-F32 from BrainSpawn" }).ClickAsync();
        await Assertions.Expect(page.Locator("#added-models [data-model]")).ToHaveCountAsync(0);
        Assert.Equal(1_185_376, await page.EvaluateAsync<long>("async () => (await (await (await (await (await navigator.storage.getDirectory()).getDirectoryHandle('my models')).getDirectoryHandle('Small')).getFileHandle('My-Stories-F32.gguf')).getFile()).size"));
        lock (asked) Assert.DoesNotContain(asked, url => url.Contains("Stories-F32", StringComparison.OrdinalIgnoreCase) || url.Contains("user-file", StringComparison.OrdinalIgnoreCase)); // the names stay here
        app.AssertClean();
    }
}
