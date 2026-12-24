using System.Text;
using System.Text.Json;
using Microsoft.Playwright;
using Xunit.Abstractions;

namespace BrainSpawn.Web.Tests;

/// <summary>The pages Create and Library in a browser.</summary>
public sealed class CreateTests(Site site, ITestOutputHelper output) : IClassFixture<Site>
{
    const string Emma = "kokoro:bf_emma", Bread = "Good morning. The bread is ready, and it is still warm. Put the butter on the table and call the children, and tell them to wash their hands before they sit down. Then open the window, because the kitchen is far too warm, and bring the good knife and the wooden board. There is honey in the cupboard on the left, behind the tea, and the milk is in the fridge. When everybody has eaten, somebody has to clean the table and put the rest of the bread into the box.";

    /// <summary>Something that was made before: a tone of two seconds, as the page writes it.</summary>
    static async Task<(string Id, string Name, byte[] File)> PutAsync(AppRig app, string prompt, string name, int minutesAgo)
    {
        const int Rate = 24_000;
        var file = new MemoryStream();
        using (var writer = new BinaryWriter(file, Encoding.ASCII, leaveOpen: true))
        {
            void Letters(string four) => writer.Write(Encoding.ASCII.GetBytes(four));
            Letters("RIFF"); writer.Write(36 + Rate * 2 * 4);
            Letters("WAVE"); Letters("fmt "); writer.Write(16); writer.Write((short)3); writer.Write((short)1); writer.Write(Rate); writer.Write(Rate * 4); writer.Write((short)4); writer.Write((short)32);
            Letters("data"); writer.Write(Rate * 2 * 4);
            for (var i = 0; i < Rate * 2; i++) writer.Write(MathF.Sin(i * .1f) / 4);
        }
        var id = Guid.NewGuid().ToString("N");
        var about = JsonSerializer.Serialize(new { id, kind = "speech", prompt, model = "kokoro-82m", at = DateTimeOffset.Now.AddMinutes(-minutesAgo), voice = Emma, fileName = name, bytes = file.Length, seconds = 2 });
        await app.Page.EvaluateAsync("""
            async ([id, about, name, sound]) => {
                const root = await navigator.storage.getDirectory();
                for (const [folder, file, content] of [['made', id + '.json', about], ['made-files', name, Uint8Array.from(atob(sound), c => c.charCodeAt(0))]]) {
                    const stream = await (await (await root.getDirectoryHandle(folder, { create: true })).getFileHandle(file, { create: true })).createWritable();
                    await stream.write(content);
                    await stream.close();
                }
            }
            """, new[] { id, about, name, Convert.ToBase64String(file.ToArray()) });
        return (id, name, file.ToArray());
    }

    static Task<string> FilesAsync(IPage page) => page.EvaluateAsync<string>("""
        async () => {
            const names = [], root = await navigator.storage.getDirectory();
            for (const folder of ['made', 'made-files']) for await (const name of (await root.getDirectoryHandle(folder, { create: true })).keys()) names.push(name);
            return names.sort().join('|');
        }
        """);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task What_was_made_can_be_heard_saved_used_again_and_deleted(bool phone)
    {
        await using var app = await AppRig.OpenAsync(site, "library", phone ? ColorScheme.Light : ColorScheme.Dark, phone ? 390 : 1280, phone ? 780 : 860, phone);
        var page = app.Page;
        await Assertions.Expect(page.Locator("#nothing-yet")).ToBeVisibleAsync();
        await app.ShotAsync($"library-empty{(phone ? "-phone" : "")}");
        await PutAsync(app, "Good night, and sleep well.", "Good night and sleep well 1a2b3c.wav", 90);
        var (id, name, file) = await PutAsync(app, Bread, "Good morning The bread is ready 4d5e6f.wav", 5);
        await app.ReloadAsync();
        var cards = page.Locator(".made");
        await Assertions.Expect(cards).ToHaveCountAsync(2);
        await Assertions.Expect(cards.First).ToHaveAttributeAsync("data-made", id); // the newest
        await Assertions.Expect(cards.First.Locator(".made-foot .note")).ToContainTextAsync("Emma, 0:02, ");
        await app.ShotAsync($"library{(phone ? "-phone" : "")}");

        await cards.First.Locator("audio").EvaluateAsync("sound => { sound.volume = 0; return sound.play(); }");
        await Assertions.Expect(cards.First.Locator("audio")).ToHaveJSPropertyAsync("ended", true); // to its end
        Assert.Equal(2, await cards.First.Locator("audio").EvaluateAsync<double>("sound => sound.duration"), 0.01);

        var download = await page.RunAndWaitForDownloadAsync(() => cards.First.GetByLabel("Save as a file").ClickAsync());
        Assert.Equal(name, download.SuggestedFilename);
        Assert.Equal(file, await File.ReadAllBytesAsync(await download.PathAsync()));

        await cards.First.GetByLabel("Use the text again").ClickAsync();
        await Assertions.Expect(page.Locator("#create-text")).ToHaveValueAsync(Bread);
        await Assertions.Expect(page.Locator("#create-voice")).ToHaveValueAsync(Emma);
        await app.ShotAsync($"create{(phone ? "-phone" : "")}");

        await page.EvaluateAsync("location.hash = '#/library'");
        await cards.First.GetByLabel("Delete").ClickAsync();
        await Assertions.Expect(cards).ToHaveCountAsync(1);
        Assert.DoesNotContain("Good morning", await FilesAsync(page));
        Assert.DoesNotContain(id, await FilesAsync(page));
        await app.ReloadAsync();
        await Assertions.Expect(cards).ToHaveCountAsync(1);
        app.AssertClean();
    }

    [Fact]
    public async Task Without_its_voices_nothing_is_made_and_nothing_is_downloaded()
    {
        await using var app = await AppRig.OpenAsync(site, "create", ColorScheme.Dark);
        var page = app.Page;
        await Assertions.Expect(page.Locator("#create-needs .switch")).ToContainTextAsync("340 MB");
        await page.Locator("#create-text").FillAsync("Good morning.");
        await Assertions.Expect(page.Locator("#create-start")).ToBeDisabledAsync();
        await Assertions.Expect(page.Locator("#create-listen")).ToBeDisabledAsync();
        await app.ShotAsync("create-without-voices");
        await page.EvaluateAsync("location.hash = '#/models'");
        await Assertions.Expect(page.Locator("#create")).ToHaveCountAsync(0);
        await page.EvaluateAsync("location.hash = '#/create'");
        await Assertions.Expect(page.Locator("#create-text")).ToHaveValueAsync("Good morning."); // still there
        app.AssertClean();
    }

    /// <summary>With the real model on a real chip: a long and a short text one after the other, and the user goes elsewhere meanwhile.</summary>
    [RealChipFact]
    public async Task A_text_becomes_a_sound_file_in_the_browser()
    {
        await using var app = await AppRig.OpenOnDiskAsync(site);
        var page = app.Page;
        await page.EvaluateAsync("location.hash = '#/create'");
        await page.Locator("#create-needs").GetByText("Download", new() { Exact = true }).ClickAsync();
        await VoiceTests.UntilAsync(app, "document.querySelector('#create-needs') === null", 600);
        await page.Locator("#create-text").FillAsync("Good morning. The bread is ready, and it is still warm. " + string.Concat(Enumerable.Repeat("Put the butter on the table, and call the children before it gets cold. ", 5)));
        await page.Locator("#create-start").ClickAsync();
        await Assertions.Expect(page.Locator("#create-text")).ToHaveValueAsync("");
        await page.Locator("#create-text").FillAsync("Good night.");
        await page.Locator("#create-start").ClickAsync();
        await Assertions.Expect(page.Locator("#making [data-state=waits]")).ToHaveCountAsync(1);
        await app.ShotAsync("create-in-work");
        await page.EvaluateAsync("location.hash = '#/library'");
        await VoiceTests.UntilAsync(app, "document.querySelectorAll('.made').length === 2 && !document.querySelector('#making')", 240);
        await app.ShotAsync("library-made");
        var facts = await page.EvaluateAsync<string>("""
            async () => {
                const all = [];
                for (const sound of document.querySelectorAll('.made audio')) {
                    const samples = (await new OfflineAudioContext(1, 1, 24000).decodeAudioData(await (await fetch(sound.src)).arrayBuffer())).getChannelData(0);
                    all.push([samples.length / 24000, Math.sqrt(samples.reduce((sum, x) => sum + x * x, 0) / samples.length)]);
                }
                return JSON.stringify(all);
            }
            """);
        output.WriteLine($"[seconds, loudness]: {facts}");
        var made = JsonSerializer.Deserialize<double[][]>(facts)!; // the newest first
        Assert.InRange(made[0][0], 0.5, 2);
        Assert.InRange(made[1][0], 18, 40);
        Assert.All(made, m => Assert.InRange(m[1], 0.02, 0.3)); // speech, neither silence nor noise
        app.AssertClean();
    }
}
