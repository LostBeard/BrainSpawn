using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using BrainSpawn.TestTools;
using Microsoft.Playwright;
using Xunit.Abstractions;

namespace BrainSpawn.Web.Tests;

/// <summary>The pages Create and Library in a browser.</summary>
public sealed class CreateTests(Site site, ITestOutputHelper output) : IClassFixture<Site>
{
    const string Emma = "kokoro:bf_emma", Bread = "Good morning. The bread is ready, and it is still warm. Put the butter on the table and call the children, and tell them to wash their hands before they sit down. Then open the window, because the kitchen is far too warm, and bring the good knife and the wooden board. There is honey in the cupboard on the left, behind the tea, and the milk is in the fridge. When everybody has eaten, somebody has to clean the table and put the rest of the bread into the box.";

    /// <summary>Something that was made before: a tone of two seconds, as the page writes it.</summary>
    const string RecordedWords = "This is my own voice, and I agree that this device may speak with it.";

    static async Task<(string Id, string Name, byte[] File)> PutAsync(AppRig app, string prompt, string name, int minutesAgo, string kind = "speech", string voice = Emma, Dictionary<string, string>? cast = null)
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
        var about = JsonSerializer.Serialize(new { id, kind, prompt, model = "kokoro-82m", at = DateTimeOffset.Now.AddMinutes(-minutesAgo), voice, fileName = name, bytes = file.Length, seconds = 2, cast = cast?.Select(r => new { name = r.Key, voice = r.Value }) });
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

        await cards.First.GetByLabel("Reuse the description").ClickAsync();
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

    /// <summary>The page finds the people in a text by itself. Nothing is said here, there is no model.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_conversation_gets_a_voice_for_each_person(bool phone)
    {
        await using var app = await AppRig.OpenAsync(site, "create", phone ? ColorScheme.Light : ColorScheme.Dark, phone ? 360 : 1280, phone ? 740 : 860, phone);
        var (page, text) = (app.Page, app.Page.Locator("#create-text"));
        await page.Locator("#make-speech").ClickAsync();
        await Assertions.Expect(page.Locator("#create-how-cast")).ToBeVisibleAsync();
        await text.FillAsync("Ingredients: flour and water.\nMethod: mix them.");
        await Assertions.Expect(page.Locator("#create-cast")).Not.ToBeCheckedAsync(); // these may be headings
        await Assertions.Expect(page.Locator("#create-roles")).ToHaveCountAsync(0);
        await text.FillAsync("The kitchen was quiet.\n\nAnn: Is the bread ready?\nBen: Give it five more minutes.\nAnn: Then I'll lay the table.");
        await Assertions.Expect(page.Locator("#create-cast")).ToBeCheckedAsync();
        var roles = page.Locator("#create-roles [data-role]");
        await Assertions.Expect(roles).ToHaveCountAsync(2);
        var ann = page.GetByLabel("Voice of Ann", new() { Exact = true });
        Assert.NotEqual(await ann.InputValueAsync(), await page.GetByLabel("Voice of Ben", new() { Exact = true }).InputValueAsync());
        await ann.SelectOptionAsync(Emma);
        await text.FillAsync("Ann: Is the bread ready?\nBen: Give it five more minutes.\nAnn: Then I'll lay the table.\nCleo: And I'll get the butter.");
        await Assertions.Expect(roles).ToHaveCountAsync(3);
        await Assertions.Expect(ann).ToHaveValueAsync(Emma); // as chosen, whatever else is typed
        Assert.True(await page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= innerWidth"));
        await page.Locator("#create-roles").ScrollIntoViewIfNeededAsync();
        await app.ShotAsync($"create-conversation{(phone ? "-phone" : "")}");
        await page.Locator("#create-cast").UncheckAsync();
        await Assertions.Expect(roles).ToHaveCountAsync(0);

        // One that was made before says who is in it, and can be made again with the same voices.
        await PutAsync(app, "Ann: Hello.\nBen: Hi.", "Ann Hello Ben Hi 7a8b9c.wav", 3, cast: new() { ["Ann"] = "kokoro:af_bella", ["Ben"] = Emma });
        await page.EvaluateAsync("location.hash = '#/library'");
        await app.ReloadAsync();
        await Assertions.Expect(page.Locator(".made .made-foot .note")).ToContainTextAsync("The voices of Ann and Ben, 0:02, ");
        await page.GetByLabel("Reuse the description").ClickAsync();
        var ben = page.GetByLabel("Voice of Ben", new() { Exact = true });
        await Assertions.Expect(ben).ToHaveValueAsync(Emma);
        await Assertions.Expect(page.Locator("#create-needs [data-model]")).ToHaveCountAsync(1);

        // Somebody who was recorded can be one of them. For that a second model is needed.
        var (max, _, _) = await PutAsync(app, RecordedWords, "Voice of Max 1a2b3c.wav", 5, "recording", "Max");
        await app.ReloadAsync();
        await page.GetByLabel("Reuse the description").First.ClickAsync();
        await ben.SelectOptionAsync(new SelectOptionValue { Label = "Max" });
        await Assertions.Expect(ben).ToHaveValueAsync(max);
        await Assertions.Expect(page.GetByLabel("Listen to the voice of Ben")).ToHaveCountAsync(0);
        await Assertions.Expect(page.Locator("#create-needs [data-model='zipvoice-distill']")).ToBeVisibleAsync();
        await Assertions.Expect(page.Locator("#create-needs [data-model='kokoro-82m']")).ToBeVisibleAsync();
        await page.Locator("#create-voice").SelectOptionAsync(max); // the narrator has nothing to say here
        await Assertions.Expect(page.Locator("#create-needs [data-model]")).ToHaveCountAsync(2);
        await page.GetByLabel("Voice of Ann", new() { Exact = true }).SelectOptionAsync(max);
        await Assertions.Expect(page.Locator("#create-needs [data-model='kokoro-82m']")).ToHaveCountAsync(0);
        await ben.SelectOptionAsync(Emma);
        Assert.True(await page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= innerWidth"));
        await page.Locator("#create-roles").ScrollIntoViewIfNeededAsync();
        await app.ShotAsync($"create-conversation-recorded{(phone ? "-phone" : "")}");
        app.AssertClean();
    }

    /// <summary>The toy knows nothing but children's stories, so this is about the page. What a real model writes is in the server's ScriptTests.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_chat_model_writes_what_is_to_be_said(bool phone)
    {
        await using var app = await AppRig.OpenAsync(site, "create", phone ? ColorScheme.Light : ColorScheme.Dark, phone ? 360 : 1280, phone ? 740 : 860, phone);
        var (page, text, write) = (app.Page, app.Page.Locator("#create-text"), app.Page.Locator("#script-write"));
        await page.Locator("#make-speech").ClickAsync();
        await text.FillAsync("This is mine.");
        await page.Locator("#write-script summary").ClickAsync();
        await Assertions.Expect(page.Locator("#script-model")).ToBeEnabledAsync(new() { Timeout = 60_000 });
        await Assertions.Expect(write).ToBeDisabledAsync();
        await page.Locator("#script-topic").FillAsync("A dog and a red ball");
        await page.Locator("#script-model").SelectOptionAsync("tinystories:260k");
        await write.ClickAsync();
        await Assertions.Expect(page.Locator("#script-problem")).ToContainTextAsync("isn't on this device yet");

        await page.EvaluateAsync("location.hash = '#/models'");
        await page.Locator("[data-model='tinystories:260k']").GetByText("Download", new() { Exact = true }).ClickAsync();
        await Assertions.Expect(page.Locator("[data-model='tinystories:260k']").GetByText("Use", new() { Exact = true })).ToBeVisibleAsync(new() { Timeout = 120_000 });
        await page.EvaluateAsync("location.hash = '#/create'");
        await page.Locator("#write-script summary").ClickAsync();
        await Assertions.Expect(page.Locator("#script-topic")).ToHaveValueAsync("A dog and a red ball"); // still there
        await page.Locator("#script-model").SelectOptionAsync("tinystories:260k");
        await write.ClickAsync();
        await Assertions.Expect(text).ToHaveValueAsync(new System.Text.RegularExpressions.Regex("^This is mine\\.\n\n[\\s\\S]{20}"), new() { Timeout = 180_000 });
        await page.Locator("#script-stop").ClickAsync();
        await Assertions.Expect(write).ToBeEnabledAsync(new() { Timeout = 30_000 });
        await Assertions.Expect(page.Locator("#script-check")).ToBeVisibleAsync();
        await Assertions.Expect(page.Locator("#script-problem")).ToHaveCountAsync(0);
        Assert.True(await page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= innerWidth"));
        await page.Locator("#write-script").ScrollIntoViewIfNeededAsync();
        await app.ShotAsync($"create-write{(phone ? "-phone" : "")}");
        app.AssertClean();
    }

    /// <summary>Two pictures that were made before, one square and one tall, as the page keeps them.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_picture_is_shown_saved_used_again_and_deleted(bool phone)
    {
        await using var app = await AppRig.OpenAsync(site, "library", phone ? ColorScheme.Light : ColorScheme.Dark, phone ? 390 : 1280, phone ? 780 : 860, phone);
        var page = app.Page;
        await Assertions.Expect(page.Locator("#nothing-yet")).ToBeVisibleAsync();
        const string Fox = "A red fox in the snow, in the light of early morning.";
        string[] ids = [Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("N")];
        foreach (var (id, model, width, height, minutes) in new[] { (ids[0], "flux2-klein", 512, 768, 5), (ids[1], "sd-turbo", 512, 512, 2) })
        {
            var about = JsonSerializer.Serialize(new { id, kind = "picture", prompt = Fox, model, at = DateTimeOffset.Now.AddMinutes(-minutes), width, height, seed = 7, fileName = $"A red fox {id[..6]}.png", bytes = 4_321, took = model == "flux2-klein" ? 132.4 : 0 });
            await page.EvaluateAsync("""
                async ([id, about, name, width, height]) => {
                    const canvas = new OffscreenCanvas(+width, +height), paint = canvas.getContext('2d'), sky = paint.createLinearGradient(0, 0, 0, +height);
                    sky.addColorStop(0, '#f6b26b'); sky.addColorStop(1, '#dfe9f5');
                    paint.fillStyle = sky; paint.fillRect(0, 0, +width, +height);
                    paint.fillStyle = '#c0451f'; paint.beginPath(); paint.arc(width / 2, height * .6, 90, 0, 7); paint.fill();
                    const picture = await canvas.convertToBlob(), root = await navigator.storage.getDirectory();
                    for (const [folder, file, content] of [['made', id + '.json', about.replace('4321', picture.size)], ['made-files', name, picture]]) {
                        const stream = await (await (await root.getDirectoryHandle(folder, { create: true })).getFileHandle(file, { create: true })).createWritable();
                        await stream.write(content);
                        await stream.close();
                    }
                }
                """, new[] { id, about, $"A red fox {id[..6]}.png", $"{width}", $"{height}" });
        }
        await app.ReloadAsync();
        var cards = page.Locator(".made");
        await Assertions.Expect(cards).ToHaveCountAsync(2);
        await page.EvaluateAsync("location.hash = '#/models'"); // how long it takes: here if that is known, and else where it was measured
        await Assertions.Expect(page.Locator("[data-model='flux2-klein'] [data-takes]")).ToHaveTextAsync("Made a 512 x 768 picture in about 2 minutes on this device");
        await Assertions.Expect(page.Locator("[data-model='sd-turbo'] [data-takes]")).ToHaveTextAsync("Made a 512 x 512 picture in about 20 seconds on a GeForce RTX 2060 with 12 GB of memory, in the desktop app");
        await page.Locator("[data-model='sd-turbo']").ScrollIntoViewIfNeededAsync();
        await app.ShotAsync($"models-takes{(phone ? "-phone" : "")}");
        await page.EvaluateAsync("location.hash = '#/library'");
        await Assertions.Expect(cards.First).ToHaveAttributeAsync("data-made", ids[1]);
        await Assertions.Expect(cards.First.Locator(".made-foot .note")).ToContainTextAsync("SD-Turbo, 512 x 512, seed 7, ");
        await Assertions.Expect(cards.First.Locator("audio")).ToHaveCountAsync(0);
        await page.WaitForFunctionAsync("document.querySelector('.made img').naturalWidth === 512");
        await app.ShotAsync($"library-pictures{(phone ? "-phone" : "")}");
        const string Fits = "[...document.querySelectorAll('.made img')].every(i => i.getBoundingClientRect().right <= innerWidth && i.getBoundingClientRect().height <= innerHeight * .81)";
        Assert.True(await page.EvaluateAsync<bool>(Fits), "A picture is larger than the window.");
        var (left, right) = ((await cards.First.BoundingBoxAsync())!, (await cards.Last.BoundingBoxAsync())!);
        Assert.Equal(phone, right.Y > left.Y + 10); // side by side where there is room
        await cards.Last.Locator(".look").ClickAsync();
        await Assertions.Expect(cards.Last.Locator(".look")).ToHaveAttributeAsync("aria-pressed", "true");
        Assert.True(await page.EvaluateAsync<bool>(Fits), "A large picture is larger than the window.");
        await page.WaitForFunctionAsync("(card => card.top >= 0 && card.top < innerHeight / 3)(document.querySelector('.made.large').getBoundingClientRect())"); // the page has followed it
        await app.ShotAsync($"library-picture-large{(phone ? "-phone" : "")}");

        var download = await page.RunAndWaitForDownloadAsync(() => cards.First.GetByLabel("Save as a file").ClickAsync());
        Assert.Equal($"A red fox {ids[1][..6]}.png", download.SuggestedFilename);
        Assert.Equal([0x89, 0x50, 0x4E, 0x47], (await File.ReadAllBytesAsync(await download.PathAsync()))[..4]);

        await cards.Last.GetByLabel("Reuse the description").ClickAsync();
        await Assertions.Expect(page.Locator("#create-words")).ToHaveValueAsync(Fox);
        await Assertions.Expect(page.Locator("#create-size")).ToHaveValueAsync("512x768");
        await app.ShotAsync($"create-picture{(phone ? "-phone" : "")}");

        await page.EvaluateAsync("location.hash = '#/library'");
        await cards.First.GetByLabel("Delete").ClickAsync();
        await Assertions.Expect(cards).ToHaveCountAsync(1);
        Assert.DoesNotContain(ids[1][..6], await FilesAsync(page));
        app.AssertClean();
    }

    /// <summary>A photo from the user's folder, larger than the models take, is kept in the library. Then it is what the next picture is made from.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_picture_of_the_users_can_be_changed(bool phone)
    {
        await using var app = await AppRig.OpenAsync(site, "library", phone ? ColorScheme.Dark : ColorScheme.Light, phone ? 390 : 1280, phone ? 780 : 860, phone);
        var page = app.Page;
        await Assertions.Expect(page.Locator("#nothing-yet")).ToBeVisibleAsync();
        async Task<byte[]> PhotoAsync(string colour) => Convert.FromBase64String(await page.EvaluateAsync<string>("""
            async colour => {
                const canvas = new OffscreenCanvas(2000, 1500), paint = canvas.getContext('2d');
                paint.fillStyle = colour; paint.fillRect(0, 0, 2000, 1500);
                paint.fillStyle = '#ffffff'; paint.beginPath(); paint.arc(1000, 900, 300, 0, 7); paint.fill();
                return btoa(String.fromCharCode(...new Uint8Array(await (await canvas.convertToBlob({ type: 'image/jpeg' })).arrayBuffer())));
            }
            """, colour));
        await page.EvaluateAsync("location.hash = '#/create'");
        await page.Locator("#create-bring").SetInputFilesAsync(new FilePayload { Name = "The old boat.jpg", MimeType = "image/jpeg", Buffer = await PhotoAsync("#24557a") });
        var sources = page.Locator("#create-from .source");
        await Assertions.Expect(sources).ToHaveCountAsync(1);
        await page.WaitForFunctionAsync("document.querySelector('#create-from img')?.naturalWidth === 1182");
        await Assertions.Expect(page.Locator("#create-needs [data-model]")).ToHaveCountAsync(1); // the other one cannot change pictures
        await Assertions.Expect(page.Locator("#create-needs [data-model='flux2-klein']")).ToBeVisibleAsync();
        await Assertions.Expect(page.Locator("#create-size")).ToHaveValueAsync("1024x768"); // like it
        await page.Locator("#create-bring").SetInputFilesAsync(new FilePayload { Name = "notes.jpg", MimeType = "image/jpeg", Buffer = "no picture at all"u8.ToArray() });
        await Assertions.Expect(page.Locator("#create-form [role=alert]")).ToContainTextAsync("can't open that picture");
        await Assertions.Expect(sources).ToHaveCountAsync(1);
        await page.Locator("#create-bring").SetInputFilesAsync(new FilePayload { Name = "A red door.jpg", MimeType = "image/jpeg", Buffer = await PhotoAsync("#a03020") });
        await Assertions.Expect(sources).ToHaveCountAsync(2);
        await Assertions.Expect(page.Locator("#create-form [role=alert]")).ToHaveCountAsync(0);
        await page.Locator("#create-words").FillAsync("Put the boat in front of the door.");
        await app.ShotAsync($"create-change{(phone ? "-phone" : "")}");
        await page.GetByLabel("Leave out: The old boat").ClickAsync();
        await Assertions.Expect(sources).ToHaveCountAsync(1);

        await page.EvaluateAsync("location.hash = '#/library'");
        var cards = page.Locator(".made");
        await Assertions.Expect(cards).ToHaveCountAsync(2); // left out there, but still here
        await Assertions.Expect(cards.Last).ToContainTextAsync("The old boat");
        await Assertions.Expect(cards.Last.Locator(".made-foot .note")).ToContainTextAsync("Yours, 1182 x 886");
        await Assertions.Expect(cards.Last.GetByLabel("Reuse the description")).ToHaveCountAsync(0);
        await page.WaitForFunctionAsync("[...document.querySelectorAll('.made img')].filter(i => i.naturalWidth === 1182).length === 2");
        await app.ShotAsync($"library-yours{(phone ? "-phone" : "")}");
        Assert.True(await page.EvaluateAsync<bool>("[...document.querySelectorAll('.made-foot .note')].every(n => n.getBoundingClientRect().width >= 170)"), "What is said about a picture is squeezed beside its buttons.");
        await cards.Last.GetByLabel("Change this picture").ClickAsync();
        await Assertions.Expect(sources).ToHaveCountAsync(2);

        await page.EvaluateAsync("location.hash = '#/library'");
        await cards.First.GetByLabel("Delete").ClickAsync();
        await Assertions.Expect(cards).ToHaveCountAsync(1);
        await page.EvaluateAsync("location.hash = '#/create'");
        await Assertions.Expect(sources).ToHaveCountAsync(1); // what is gone is not made from
        app.AssertClean();
    }

    [Fact]
    public async Task Without_its_voices_nothing_is_made_and_nothing_is_downloaded()
    {
        await using var app = await AppRig.OpenAsync(site, "create", ColorScheme.Dark);
        var page = app.Page;
        await Assertions.Expect(page.Locator("#create-needs .switch")).ToHaveCountAsync(2); // two that draw
        await page.Locator("#create-words").FillAsync("A red fox in the snow.");
        await Assertions.Expect(page.Locator("#create-start")).ToBeDisabledAsync();
        await app.ShotAsync("create-without-painter");
        await page.Locator("#make-speech").ClickAsync();
        await Assertions.Expect(page.Locator("#create-needs .switch")).ToContainTextAsync("340 MB");
        await page.Locator("#create-text").FillAsync("Good morning.");
        await Assertions.Expect(page.Locator("#create-start")).ToBeDisabledAsync();
        await Assertions.Expect(page.Locator("#create-listen")).ToBeDisabledAsync();
        await app.ShotAsync("create-without-voices");
        await page.EvaluateAsync("location.hash = '#/models'");
        await Assertions.Expect(page.Locator("#create")).ToHaveCountAsync(0);
        await page.EvaluateAsync("location.hash = '#/create'");
        await Assertions.Expect(page.Locator("#create-text")).ToHaveValueAsync("Good morning."); // still there
        await page.Locator("#make-picture").ClickAsync();
        await Assertions.Expect(page.Locator("#create-words")).ToHaveValueAsync("A red fox in the snow.");
        app.AssertClean();
    }

    /// <summary>A person's voice is a thing of the library. What speaks with it is another model than for the natural voices, and before anyone records theirs they read what for.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_voice_of_a_person_can_be_chosen_and_another_one_added(bool phone)
    {
        await using var app = await AppRig.OpenAsync(site, "library", phone ? ColorScheme.Light : ColorScheme.Dark, phone ? 390 : 1280, phone ? 780 : 860, phone);
        var (page, end) = (app.Page, phone ? "-phone" : "");
        var (id, _, _) = await PutAsync(app, "This is my own voice, and I agree that this device may speak with it.", "Voice of Anna 1a2b3c.wav", 5, "recording", "Anna");
        await PutAsync(app, Bread, "Good morning The bread is ready 4d5e6f.wav", 9);
        await app.ReloadAsync();
        var card = page.Locator(".made[data-kind=recording]");
        await Assertions.Expect(card.Locator(".made-foot .note")).ToContainTextAsync("The voice of Anna, 0:02, ");
        await Assertions.Expect(card.GetByLabel("Reuse the description")).ToHaveCountAsync(0);
        await page.GetByRole(AriaRole.Button, new() { Name = "Voices" }).ClickAsync();
        await Assertions.Expect(page.Locator(".made")).ToHaveCountAsync(1);
        await app.ShotAsync("library-voice" + end);

        await card.GetByLabel("Use this voice").ClickAsync();
        await Assertions.Expect(page.Locator("#create-voice")).ToHaveValueAsync(id);
        await Assertions.Expect(page.Locator("#create-voice optgroup[label=Recorded] option")).ToHaveTextAsync("Anna");
        await Assertions.Expect(page.Locator("#create-recording")).ToHaveJSPropertyAsync("duration", 2);
        var needs = page.Locator("#create-needs .switch");
        await Assertions.Expect(needs).ToHaveAttributeAsync("data-model", "zipvoice-distill");
        await Assertions.Expect(needs).ToContainTextAsync("184 MB");
        await Assertions.Expect(needs).ToContainTextAsync("doesn't allow commercial use");
        await page.Locator("#create-text").FillAsync("Good evening.");
        await Assertions.Expect(page.Locator("#create-start")).ToBeDisabledAsync();
        await app.ShotAsync("create-voice" + end);
        await page.Locator("#create-voice").SelectOptionAsync(Emma);
        await Assertions.Expect(needs).ToHaveAttributeAsync("data-model", "kokoro-82m");
        await Assertions.Expect(page.Locator("#create-recording")).ToHaveCountAsync(0);

        await page.Locator("#create-add-voice").ClickAsync();
        await Assertions.Expect(page.Locator("#voice-words")).ToContainTextAsync("I agree that this device may speak with it");
        await Assertions.Expect(page.Locator("#voice-needs .switch")).ToHaveAttributeAsync("data-model", "whisper-tiny");
        await page.Locator("#voice-name").FillAsync("Ben");
        await Assertions.Expect(page.Locator("#voice-record")).ToBeDisabledAsync(); // nothing here can listen yet
        await page.Locator("#voice-card").ScrollIntoViewIfNeededAsync();
        await app.ShotAsync("create-add-voice" + end);
        await page.Locator("#voice-close").ClickAsync();
        await Assertions.Expect(page.Locator("#voice-card")).ToHaveCountAsync(0);

        await page.Locator("#create-voice").SelectOptionAsync(id);
        await page.Locator(".made[data-kind=recording]").GetByLabel("Delete").ClickAsync();
        await Assertions.Expect(page.Locator("#create-voice optgroup[label=Recorded]")).ToHaveCountAsync(0);
        await Assertions.Expect(page.Locator("#create-voice")).Not.ToHaveValueAsync(id);
        Assert.DoesNotContain(id, await FilesAsync(page));
        app.AssertClean();
    }

    /// <summary>Before its 10 GB are downloaded, everyone reads whom the licence forbids what.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task What_a_video_needs_is_said_before(bool phone)
    {
        await using var app = await AppRig.OpenAsync(site, "create", phone ? ColorScheme.Light : ColorScheme.Dark, phone ? 390 : 1280, phone ? 780 : 860, phone);
        var page = app.Page;
        await page.Locator("#create-words").FillAsync("A red fox walks through the snow.");
        await page.Locator("#make-video").ClickAsync();
        var row = page.Locator("#create-needs .switch");
        await Assertions.Expect(row).ToContainTextAsync("10.0 GB");
        await Assertions.Expect(row).ToContainTextAsync("Companies with annual revenue of $10 million or more must buy a license for commercial use");
        await Assertions.Expect(row.GetByText("its license")).ToHaveAttributeAsync("href", new Regex("^https://.+LICENSE.txt$"));
        await Assertions.Expect(page.Locator("#create-words")).ToHaveValueAsync("A red fox walks through the snow."); // the same words for either
        await Assertions.Expect(page.Locator("#create-start")).ToBeDisabledAsync();
        Assert.Equal(("4", "704x480"), (await page.Locator("#create-seconds").InputValueAsync(), await page.Locator("#create-size").InputValueAsync()));
        await app.ShotAsync($"create-video{(phone ? "-phone" : "")}");
        app.AssertClean();
    }

    /// <summary>Two 3D objects that were made before: each is shown when it is asked for, one at a time, and turned with the mouse and the keys.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_3D_object_is_turned_saved_and_deleted(bool phone)
    {
        await using var app = await AppRig.OpenAsync(site, "library", phone ? ColorScheme.Light : ColorScheme.Dark, phone ? 390 : 1280, phone ? 780 : 860, phone);
        var page = app.Page;
        await Assertions.Expect(page.Locator("#nothing-yet")).ToBeVisibleAsync();
        string[] ids = [.. Enumerable.Range(0, 3).Select(_ => Guid.NewGuid().ToString("N"))];
        var globe = Globe.File();
        foreach (var (at, file, about) in new[]
        {
            (0, "", JsonSerializer.Serialize(new { id = ids[0], kind = "given", prompt = "A beach ball", model = "", at = DateTimeOffset.Now.AddMinutes(-9), width = 320, height = 240, fileName = $"A beach ball {ids[0][..6]}.png", bytes = 4_321 })),
            (1, Convert.ToBase64String(globe), JsonSerializer.Serialize(new { id = ids[1], kind = "object", prompt = "A beach ball", model = "trellis2", at = DateTimeOffset.Now.AddMinutes(-5), seed = 7, from = ids[0], fileName = $"A beach ball {ids[1][..6]}.glb", bytes = globe.Length })),
            (2, Convert.ToBase64String(globe), JsonSerializer.Serialize(new { id = ids[2], kind = "object", prompt = "Another ball", model = "trellis2", at = DateTimeOffset.Now.AddMinutes(-2), seed = 8, from = Guid.NewGuid().ToString("N"), fileName = $"Another ball {ids[2][..6]}.glb", bytes = globe.Length })),
        })
            await page.EvaluateAsync("""
                async ([id, about, text]) => {
                    let content = Uint8Array.from(atob(text), c => c.charCodeAt(0));
                    if (!text) {
                        const canvas = new OffscreenCanvas(320, 240), paint = canvas.getContext('2d');
                        paint.fillStyle = '#9ccbe8'; paint.fillRect(0, 0, 320, 240);
                        paint.fillStyle = '#c8282d'; paint.beginPath(); paint.arc(160, 120, 80, 0, 7); paint.fill();
                        content = await canvas.convertToBlob();
                        about = about.replace('4321', content.size);
                    }
                    const root = await navigator.storage.getDirectory();
                    for (const [folder, file, what] of [['made', id + '.json', about], ['made-files', JSON.parse(about).fileName, content]]) {
                        const stream = await (await (await root.getDirectoryHandle(folder, { create: true })).getFileHandle(file, { create: true })).createWritable();
                        await stream.write(what);
                        await stream.close();
                    }
                }
                """, new[] { ids[at], about, file });
        await app.ReloadAsync();
        var (first, second) = (page.Locator($"[data-made='{ids[1]}']"), page.Locator($"[data-made='{ids[2]}']"));
        await Assertions.Expect(first.Locator(".made-foot .note")).ToContainTextAsync("TRELLIS.2, seed 7, ");
        await Assertions.Expect(first.Locator(".look img")).ToHaveCountAsync(1); // the picture it was made from
        await Assertions.Expect(second.Locator(".look img")).ToHaveCountAsync(0); // which this one has lost
        await Assertions.Expect(second.GetByLabel("Make another from the same picture")).ToHaveCountAsync(0);
        Assert.False(await page.EvaluateAsync<bool>("performance.getEntriesByType('resource').some(r => r.name.includes('three.module'))"), "three.js is loaded before anybody needs it.");
        await app.ShotAsync($"library-objects{(phone ? "-phone" : "")}");

        await first.GetByLabel("View from all sides").ClickAsync();
        var view = first.Locator(".turning");
        await Assertions.Expect(view).ToHaveAttributeAsync("data-state", "shown", new() { Timeout = 30_000 });
        await Assertions.Expect(view).ToHaveAttributeAsync("data-triangles", $"{Globe.Triangles}");
        var canvas = view.Locator("canvas");
        await canvas.FocusAsync();
        await page.Keyboard.PressAsync("ArrowUp"); // from now on it moves only when it is moved
        var before = await StillAsync();
        await app.ShotAsync($"library-object-open{(phone ? "-phone" : "")}");
        Assert.True(await EdgesAreEmptyAsync(before), "It is cut off at the sides.");
        await page.Keyboard.PressAsync("ArrowRight");
        var turned = await StillAsync();
        var colours = await ColoursAsync(before);
        Assert.True(colours >= 3, $"There are {colours} colours in it, and not the stripes of the ball.");
        Assert.NotEqual(before, turned);
        var box = (await canvas.BoundingBoxAsync())!;
        await page.Mouse.MoveAsync(box.X + box.Width / 2, box.Y + box.Height / 2);
        await page.Mouse.DownAsync();
        await page.Mouse.MoveAsync(box.X + box.Width / 2 + 90, box.Y + box.Height / 2, new() { Steps = 5 });
        await page.Mouse.UpAsync();
        var dragged = await StillAsync();
        Assert.NotEqual(turned, dragged);
        await page.Mouse.MoveAsync(box.X + 20, box.Y + 20); // without a button held, nothing happens
        Assert.Equal(dragged, await StillAsync());
        var scrolled = await page.EvaluateAsync<double>("document.scrollingElement.scrollTop + [...document.querySelectorAll('*')].reduce((sum, e) => sum + e.scrollTop, 0)");
        await page.Mouse.WheelAsync(0, -300);
        var near = await StillAsync();
        Assert.NotEqual(dragged, near);
        Assert.Equal(scrolled, await page.EvaluateAsync<double>("document.scrollingElement.scrollTop + [...document.querySelectorAll('*')].reduce((sum, e) => sum + e.scrollTop, 0)")); // the page stays where it is
        await view.GetByLabel("Farther away").ClickAsync();
        Assert.NotEqual(near, await StillAsync());

        await second.GetByLabel("View from all sides").ClickAsync();
        await Assertions.Expect(second.Locator(".turning")).ToHaveAttributeAsync("data-state", "shown", new() { Timeout = 30_000 });
        await Assertions.Expect(page.Locator("canvas")).ToHaveCountAsync(1);
        await second.GetByLabel("Close the 3D object").ClickAsync();
        await Assertions.Expect(page.Locator("canvas")).ToHaveCountAsync(0);

        var download = await page.RunAndWaitForDownloadAsync(() => first.GetByLabel("Save as a file").ClickAsync());
        Assert.Equal($"A beach ball {ids[1][..6]}.glb", download.SuggestedFilename);
        Assert.Equal(globe, await File.ReadAllBytesAsync(await download.PathAsync()));

        await first.GetByLabel("Make another from the same picture").ClickAsync();
        await Assertions.Expect(page.Locator("#make-object")).ToHaveAttributeAsync("aria-pressed", "true");
        await Assertions.Expect(page.Locator("#create-from .source img")).ToHaveAttributeAsync("alt", "A beach ball");
        await Assertions.Expect(page.Locator("#create-bring")).ToHaveCountAsync(0); // one is enough
        await app.ShotAsync($"create-object{(phone ? "-phone" : "")}");

        await page.EvaluateAsync("location.hash = '#/library'");
        await first.GetByLabel("View from all sides").ClickAsync();
        await first.GetByLabel("Delete").ClickAsync();
        await Assertions.Expect(page.Locator(".made")).ToHaveCountAsync(2);
        Assert.DoesNotContain(ids[1][..6], await FilesAsync(page));
        app.AssertClean();

        // What the canvas shows, when it has shown the same twice.
        async Task<byte[]> StillAsync()
        {
            byte[] last = [];
            for (var i = 0; i < 40; i++)
            {
                await Task.Delay(100);
                var now = await canvas.ScreenshotAsync();
                if (now.AsSpan().SequenceEqual(last)) return now;
                last = now;
            }
            throw new TimeoutException("It does not come to rest.");
        }

        // Halfway down, its shadow aside, there is only the background at the left and at the right.
        Task<bool> EdgesAreEmptyAsync(byte[] png) => page.EvaluateAsync<bool>("""
            async text => {
                const image = await createImageBitmap(await (await fetch('data:image/png;base64,' + text)).blob()), canvas = new OffscreenCanvas(image.width, image.height), paint = canvas.getContext('2d', { willReadFrequently: true });
                paint.drawImage(image, 0, 0);
                const at = (x, y) => [...paint.getImageData(Math.round(x * image.width), Math.round(y * image.height), 1, 1).data].slice(0, 3), empty = at(.5, .02);
                return [.02, .98].every(x => [.3, .4, .5].every(y => at(x, y).every((v, i) => Math.abs(v - empty[i]) < 6)));
            }
            """, Convert.ToBase64String(png));

        // Strong ones, of which there are at least some.
        Task<int> ColoursAsync(byte[] png) => page.EvaluateAsync<int>("""
            async text => {
                const image = await createImageBitmap(await (await fetch('data:image/png;base64,' + text)).blob()), canvas = new OffscreenCanvas(image.width, image.height), paint = canvas.getContext('2d'), found = {};
                paint.drawImage(image, 0, 0);
                const dots = paint.getImageData(0, 0, image.width, image.height).data;
                for (let i = 0; i < dots.length; i += 4) {
                    const [r, g, b] = dots.slice(i, i + 3), most = Math.max(r, g, b), least = Math.min(r, g, b);
                    if (most - least < 70) continue;
                    const hue = r === most ? (g - b) / (most - least) : g === most ? 2 + (b - r) / (most - least) : 4 + (r - g) / (most - least), name = Math.round(hue + 6) % 6;
                    found[name] = (found[name] || 0) + 1;
                }
                return Object.values(found).filter(n => n > 200).length;
            }
            """, Convert.ToBase64String(png));
    }

    /// <summary>Before its 11 GB are downloaded, everyone can read both licences.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task What_a_3D_object_needs_is_said_before(bool phone)
    {
        await using var app = await AppRig.OpenAsync(site, "create", phone ? ColorScheme.Light : ColorScheme.Dark, phone ? 390 : 1280, phone ? 780 : 860, phone);
        var page = app.Page;
        await page.Locator("#make-object").ClickAsync();
        var row = page.Locator("#create-needs .switch");
        await Assertions.Expect(row).ToContainTextAsync("11.2 GB");
        await Assertions.Expect(row).ToContainTextAsync("doesn't allow commercial use");
        await Assertions.Expect(row.GetByRole(AriaRole.Link, new() { Name = "first" })).ToHaveAttributeAsync("href", new Regex("^https://bria.ai/"));
        await Assertions.Expect(row.GetByRole(AriaRole.Link, new() { Name = "second" })).ToHaveAttributeAsync("href", new Regex("^https://ai.meta.com/.*dinov3"));
        await Assertions.Expect(page.Locator("#create-start")).ToBeDisabledAsync();
        await app.ShotAsync($"create-object-needs{(phone ? "-phone" : "")}");
        app.AssertClean();
    }

    /// <summary>With the real model on a real chip: a mushroom on a table becomes a 3D object, and with the same seed the same one again.</summary>
    [RealChipFact]
    public async Task A_3D_object_is_made_in_the_browser()
    {
        await using var app = await AppRig.OpenOnDiskAsync(site);
        var (page, clock) = (app.Page, System.Diagnostics.Stopwatch.StartNew());
        await page.EvaluateAsync("location.hash = '#/create'");
        await page.Locator("#make-object").ClickAsync();
        await page.Locator("#create-needs").GetByText("Download", new() { Exact = true }).ClickAsync();
        await VoiceTests.UntilAsync(app, "document.querySelector('#create-needs') === null || document.querySelector('#create-needs [role=alert]') !== null", 1500);
        Assert.Equal("", string.Join(' ', await page.Locator("#create-needs [role=alert]").AllInnerTextsAsync()));
        output.WriteLine($"here after {clock.Elapsed.TotalSeconds:0} s");
        var mushroom = Convert.FromBase64String(await page.EvaluateAsync<string>("""
            async () => {
                const canvas = new OffscreenCanvas(768, 768), paint = canvas.getContext('2d'), blend = (from, to, stops) => { const g = paint.createRadialGradient(...from, ...to); stops.forEach(([at, colour]) => g.addColorStop(at, colour)); return g; };
                const oval = (x, y, w, h, fill, from = 0, to = 7) => { paint.fillStyle = fill; paint.beginPath(); paint.ellipse(x, y, w, h, 0, from, to); paint.fill(); };
                paint.fillStyle = '#cfd4d8'; paint.fillRect(0, 0, 768, 768);
                oval(420, 640, 190, 36, blend([420, 640, 20], [420, 640, 190], [[0, '#8f959a'], [1, '#cfd4d8']]));
                const stem = paint.createLinearGradient(310, 0, 460, 0); stem.addColorStop(0, '#fbf5e6'); stem.addColorStop(.5, '#eadfc4'); stem.addColorStop(1, '#a8966f');
                paint.fillStyle = stem; paint.beginPath(); paint.moveTo(325, 390); paint.quadraticCurveTo(345, 540, 305, 630); paint.quadraticCurveTo(384, 668, 463, 630); paint.quadraticCurveTo(423, 540, 443, 390); paint.fill();
                oval(384, 395, 225, 48, blend([384, 385, 30], [384, 395, 225], [[0, '#7d6a4a'], [1, '#e6d8b8']]));
                paint.fillStyle = blend([310, 215, 20], [384, 330, 270], [[0, '#ff7a5c'], [.35, '#d92b20'], [1, '#6e0f10']]);
                paint.beginPath(); paint.moveTo(155, 392); paint.bezierCurveTo(165, 80, 603, 80, 613, 392); paint.quadraticCurveTo(384, 440, 155, 392); paint.fill();
                for (const [x, y, w, h] of [[300, 230, 34, 26], [430, 205, 30, 20], [380, 310, 40, 30], [240, 330, 26, 28], [510, 300, 28, 30], [470, 375, 24, 14], [320, 385, 22, 12]]) oval(x, y, w, h, '#f4ece0');
                const file = new Uint8Array(await (await canvas.convertToBlob()).arrayBuffer());
                let text = '';
                for (let at = 0; at < file.length; at += 30000) text += String.fromCharCode(...file.subarray(at, at + 30000));
                return btoa(text);
            }
            """));
        for (var i = 1; i <= 2; i++)
        {
            await page.EvaluateAsync("location.hash = '#/create'");
            if (i == 1) await page.Locator("#create-bring").SetInputFilesAsync(new FilePayload { Name = "A mushroom.png", MimeType = "image/png", Buffer = mushroom });
            else await page.Locator("[data-kind=object]").GetByLabel("Make another from the same picture").ClickAsync();
            await Assertions.Expect(page.Locator("#create-from .source")).ToHaveCountAsync(1);
            await page.GetByText("Make the same object again").ClickAsync();
            await page.Locator("#create-seed").FillAsync("7");
            clock.Restart();
            await page.Locator("#create-start").ClickAsync();
            await page.EvaluateAsync("location.hash = '#/library'");
            string last = "";
            for (var done = false; !done && clock.Elapsed.TotalSeconds < 1500; await Task.Delay(1000))
            {
                var now = await page.EvaluateAsync<string>("document.querySelector('#making [role=status], #making [role=alert]')?.textContent.replace(/, about.*/, '') ?? ''");
                if (now != last) output.WriteLine($"  {clock.Elapsed.TotalSeconds,5:0} s {last = now}");
                done = await page.EvaluateAsync<bool>($"document.querySelectorAll('.made[data-kind=object]').length === {i} && !document.querySelector('#making') || document.querySelector('#making [role=alert]') !== null");
            }
            Assert.Equal("", string.Join(' ', await page.Locator("#making [role=alert]").AllInnerTextsAsync()));
            output.WriteLine($"object {i} after {clock.Elapsed.TotalSeconds:0} s");
        }
        var cards = page.Locator(".made[data-kind=object]");
        await app.ShotAsync("library-mushrooms");
        await cards.First.GetByLabel("View from all sides").ClickAsync();
        var view = cards.First.Locator(".turning");
        await Assertions.Expect(view).ToHaveAttributeAsync("data-state", "shown", new() { Timeout = 60_000 });
        output.WriteLine($"{await view.GetAttributeAsync("data-triangles")} triangles; {await cards.First.Locator(".made-foot .note").InnerTextAsync()}");
        await Task.Delay(500);
        await app.ShotAsync("library-mushroom-front");
        await view.Locator("canvas").FocusAsync();
        for (var i = 0; i < 21; i++) await page.Keyboard.PressAsync("ArrowRight"); // half a turn
        await Task.Delay(500);
        await app.ShotAsync("library-mushroom-back");
        // From the page itself: what a browser on another computer downloads stays there.
        var files = (await page.EvaluateAsync<string[]>("""
            async () => {
                const folder = await (await navigator.storage.getDirectory()).getDirectoryHandle('made-files'), files = [];
                for await (const [name, file] of folder.entries()) if (name.endsWith('.glb')) files.push(await file.getFile());
                files.sort((a, b) => a.lastModified - b.lastModified);
                return await Promise.all(files.map(file => new Promise(done => { const reader = new FileReader(); reader.onload = () => done(reader.result.split(',')[1]); reader.readAsDataURL(file); })));
            }
            """)).Select(Convert.FromBase64String).ToList();
        Assert.Equal(2, files.Count);
        if (Environment.GetEnvironmentVariable("BRAINSPAWN_SHOTS") is { Length: > 0 } folder) foreach (var (file, i) in files.Select((f, i) => (f, i + 1))) await File.WriteAllBytesAsync(Path.Combine(folder, $"mushroom-{i}.glb"), file);
        var (one, two) = (Outline.Of(files[0]), Outline.Of(files[1]));
        output.WriteLine($"{files[0].Length:N0} and {files[1].Length:N0} bytes{(files[0].AsSpan().SequenceEqual(files[1]) ? ", the same" : "")}; {one.Triangles:N0} and {two.Triangles:N0} triangles; widths of 0 to {one.Widths.Max():0.000}, at most {one.From(two):0.0000} apart");
        Assert.Equal("glTF"u8.ToArray(), files[0][..4]);
        Assert.InRange(int.Parse((await view.GetAttributeAsync("data-triangles"))!), 10_000, 165_000);
        Assert.InRange(one.From(two), 0, 0.03f); // with the same seed. The files are not the same: 6,591,640 and 6,584,448 bytes on 24 December 2026
        app.AssertClean();
    }

    /// <summary>With the real model on a real chip: a video from words, the same one again, and some that begin with a picture of the user's: a flat drawing, a frame of the first video, which looks like a photo, the drawing as a JPEG file with its traces, and the drawing with more words.</summary>
    [RealChipFact]
    public async Task A_video_is_made_in_the_browser()
    {
        await using var app = await AppRig.OpenOnDiskAsync(site);
        var (page, clock) = (app.Page, System.Diagnostics.Stopwatch.StartNew());
        await page.EvaluateAsync("location.hash = '#/create'");
        await page.Locator("#make-video").ClickAsync();
        await page.Locator("#create-needs").GetByText("Download", new() { Exact = true }).ClickAsync();
        await VoiceTests.UntilAsync(app, "document.querySelector('#create-needs') === null || document.querySelector('#create-needs [role=alert]') !== null", 1200);
        Assert.Equal("", string.Join(' ', await page.Locator("#create-needs [role=alert]").AllInnerTextsAsync()));
        output.WriteLine($"here after {clock.Elapsed.TotalSeconds:0} s");
        for (var i = 1; i <= 6; i++)
        {
            var frame = i != 4 ? null : await page.EvaluateAsync<string>("""
                async () => {
                    const video = [...document.querySelectorAll('.made video')].pop(), there = new Promise(done => video.addEventListener('seeked', done, { once: true }));
                    video.currentTime = 1;
                    await there;
                    await new Promise(done => setTimeout(done, 300));
                    const canvas = new OffscreenCanvas(704, 480);
                    canvas.getContext('2d').drawImage(video, 0, 0);
                    const file = new Uint8Array(await (await canvas.convertToBlob()).arrayBuffer());
                    let text = '';
                    for (let at = 0; at < file.length; at += 30000) text += String.fromCharCode(...file.subarray(at, at + 30000));
                    return btoa(text);
                }
                """);
            await page.EvaluateAsync("location.hash = '#/create'");
            if (frame is not null)
            {
                await page.Locator("#create-bring").SetInputFilesAsync(new FilePayload { Name = "The fox.png", MimeType = "image/png", Buffer = Convert.FromBase64String(frame) });
                await Assertions.Expect(page.Locator("#create-from .source")).ToHaveCountAsync(1);
            }
            if (i is 3 or 5 or 6)
            {
                var ball = Convert.FromBase64String(await page.EvaluateAsync<string>("""
                    async kind => {
                        const canvas = new OffscreenCanvas(704, 480), paint = canvas.getContext('2d');
                        paint.fillStyle = '#3d7fc4'; paint.fillRect(0, 0, 704, 480);
                        paint.fillStyle = '#d8c08a'; paint.fillRect(0, 300, 704, 180);
                        paint.fillStyle = '#c03020'; paint.beginPath(); paint.arc(200, 270, 70, 0, 7); paint.fill();
                        return btoa(String.fromCharCode(...new Uint8Array(await (await canvas.convertToBlob({ type: kind, quality: 0.35 })).arrayBuffer())));
                    }
                    """, i == 5 ? "image/jpeg" : "image/png"));
                await page.Locator("#create-bring").SetInputFilesAsync(new FilePayload { Name = i == 5 ? "A red ball.jpg" : "A red ball.png", MimeType = i == 5 ? "image/jpeg" : "image/png", Buffer = ball });
                await Assertions.Expect(page.Locator("#create-from .source")).ToHaveCountAsync(1);
            }
            await page.Locator("#create-words").FillAsync(i switch { 6 => "A red ball lies on the sand of a beach under a blue sky. It begins to roll to the right, slowly at first and then faster, turning over the sand as it goes. At the end it has left the picture on the right side, and only the sand and the sky are there.", 3 or 5 => "A red ball rolls over the sand of a beach, from left to right. The camera stands still.", 4 => "The fox walks on through the snow, with quick steps. The camera stands still.", _ => "A red fox walks slowly through fresh snow at the edge of a forest. Soft morning light, and the camera follows it." });
            await page.Locator("#create-seconds").SelectOptionAsync(i < 3 ? "2" : "1");
            await page.Locator("#create-size").SelectOptionAsync("704x480");
            await page.GetByText("Make the same video again").ClickAsync();
            await page.Locator("#create-seed").FillAsync("7");
            clock.Restart();
            await page.Locator("#create-start").ClickAsync();
            await page.EvaluateAsync("location.hash = '#/library'");
            string last = "";
            for (var done = false; !done && clock.Elapsed.TotalSeconds < 1200; await Task.Delay(1000))
            {
                var now = await page.EvaluateAsync<string>("document.querySelector('#making [role=status], #making [role=alert]')?.textContent.replace(/, about.*/, '') ?? ''");
                if (now != last) output.WriteLine($"  {clock.Elapsed.TotalSeconds,5:0} s {last = now}");
                done = await page.EvaluateAsync<bool>($"document.querySelectorAll('.made[data-kind=video]').length === {i} && !document.querySelector('#making') || document.querySelector('#making [role=alert]') !== null");
            }
            Assert.Equal("", string.Join(' ', await page.Locator("#making [role=alert]").AllInnerTextsAsync()));
            output.WriteLine($"video {i} after {clock.Elapsed.TotalSeconds:0} s");
        }
        await page.WaitForFunctionAsync("[...document.querySelectorAll('.made video')].every(v => v.readyState > 0)");
        await app.ShotAsync("library-ltx-video");
        var facts = await page.EvaluateAsync<string>("""
            async () => {
                const all = [];
                for (const video of document.querySelectorAll('.made video')) {
                    const canvas = new OffscreenCanvas(176, 120), paint = canvas.getContext('2d', { willReadFrequently: true }), at = async time => {
                        const there = new Promise(done => video.addEventListener('seeked', done, { once: true }));
                        video.currentTime = time;
                        await there;
                        await new Promise(done => setTimeout(done, 300));
                        paint.drawImage(video, 0, 0, 176, 120);
                        return paint.getImageData(0, 0, 176, 120).data;
                    };
                    const start = await at(0.02), end = await at(video.duration - 0.02), moved = start.reduce((sum, v, i) => sum + Math.abs(v - end[i]), 0) / start.length * 4 / 3;
                    const file = new Uint8Array(await (await fetch(video.src)).arrayBuffer());
                    all.push({ size: `${video.videoWidth}x${video.videoHeight}`, seconds: video.duration, moved: Math.round(moved * 10) / 10, bytes: file.length, hash: [...new Uint8Array(await crypto.subtle.digest('SHA-256', file))].slice(0, 8).map(b => b.toString(16).padStart(2, '0')).join('') });
                }
                return JSON.stringify(all);
            }
            """);
        output.WriteLine(facts);
        if (Environment.GetEnvironmentVariable("BRAINSPAWN_SHOTS") is { Length: > 0 } folder)
            for (var i = 0; i < 6; i++)
            {
                var file = await page.EvaluateAsync<string>("async i => { const file = new Uint8Array(await (await fetch(document.querySelectorAll('.made video')[i].src)).arrayBuffer()); let text = ''; for (let at = 0; at < file.length; at += 30000) text += String.fromCharCode(...file.subarray(at, at + 30000)); return btoa(text); }", i);
                await File.WriteAllBytesAsync(Path.Combine(folder, $"ltx-video-{6 - i}.mp4"), Convert.FromBase64String(file));
            }
        using var read = JsonDocument.Parse(facts);
        var (fox, ball3, again, first) = (read.RootElement[2], read.RootElement[3], read.RootElement[4], read.RootElement[5]); // the newest first
        Assert.All(new[] { first, fox }, video => Assert.True(video.GetProperty("moved").GetDouble() > 3, "Nothing moves in it."));
        Assert.Equal(first.GetProperty("hash").GetString(), again.GetProperty("hash").GetString());
        Assert.NotEqual(first.GetProperty("hash").GetString(), ball3.GetProperty("hash").GetString());
        Assert.Equal(("704x480", 49 / 24.0, 25 / 24.0), (first.GetProperty("size").GetString(), Math.Round(first.GetProperty("seconds").GetDouble() * 24) / 24, Math.Round(ball3.GetProperty("seconds").GetDouble() * 24) / 24));
        app.AssertClean();
    }

    /// <summary>With the real model on a real chip: a long and a short text one after the other, and the user goes elsewhere meanwhile.</summary>
    [RealChipFact]
    public async Task A_text_becomes_a_sound_file_in_the_browser()
    {
        await using var app = await AppRig.OpenOnDiskAsync(site);
        var page = app.Page;
        await page.EvaluateAsync("location.hash = '#/create'");
        await page.Locator("#make-speech").ClickAsync();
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

    /// <summary>
    /// The whole way with the real models on a real chip. A natural voice is the person: what it has said is what the microphone hears. In the end dictation hears what was made, so
    /// the words are checked, too.
    /// </summary>
    [RealChipFact]
    public async Task The_browser_speaks_with_the_voice_of_a_person()
    {
        const string Words = "Mix the flour with the water and a little salt. Let the dough rest for half an hour, and clean the table while you wait.", Talk = "Ann: Is the bread ready?\nBen: Give it five more minutes.\nAnn: Then I will lay the table.";
        await using var app = await AppRig.OpenOnDiskAsync(site);
        var page = app.Page;
        async Task DownloadAsync(string place)
        {
            await page.Locator(place).GetByText("Download", new() { Exact = true }).ClickAsync();
            await VoiceTests.UntilAsync(app, $"document.querySelector('{place}') === null || document.querySelector('{place} [role=alert]') !== null", 900);
            Assert.Equal("", string.Join(' ', await page.Locator(place + " [role=alert]").AllInnerTextsAsync()));
        }
        // The page shows the newest four.
        async Task MakeAsync(string text, int count)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            await page.Locator("#create-text").FillAsync(text);
            await page.Locator("#create-start").ClickAsync();
            await VoiceTests.UntilAsync(app, $"document.querySelectorAll('.made').length === {Math.Min(count, 4)} && document.querySelector('.made').innerText.includes({System.Text.Json.JsonSerializer.Serialize(text[..12])}) && !document.querySelector('#making') || document.querySelector('#making [role=alert]') !== null", 600);
            Assert.Equal("", string.Join(' ', await page.Locator("#making [role=alert]").AllInnerTextsAsync()));
            output.WriteLine($"{await page.Locator(".made .note").First.InnerTextAsync()}: after {clock.Elapsed.TotalSeconds:0} s");
        }
        await page.EvaluateAsync("location.hash = '#/create'");
        await page.Locator("#make-speech").ClickAsync();
        await DownloadAsync("#create-needs");
        await page.Locator("#create-voice").SelectOptionAsync("kokoro:am_michael");
        await page.Locator("#create-add-voice").ClickAsync();
        var toRead = await page.Locator("#voice-words").InnerTextAsync();
        await DownloadAsync("#voice-needs");
        await MakeAsync(toRead, 1);
        await page.EvaluateAsync("""
            window.saying = document.querySelector('.made audio').src;
            navigator.mediaDevices.getUserMedia = async () => {
                const context = new AudioContext({ sampleRate: 48000 }), to = context.createMediaStreamDestination(), from = context.createBufferSource();
                from.buffer = await context.decodeAudioData(await (await fetch(saying)).arrayBuffer());
                from.connect(to);
                from.start(context.currentTime + 0.5);
                window.said = false;
                from.onended = () => window.said = true;
                return to.stream;
            }; 0
            """);
        await page.Locator("#voice-name").FillAsync("Michael");
        await page.Locator("#voice-record").ClickAsync();
        await VoiceTests.UntilAsync(app, "window.said === true", 60);
        await app.ShotAsync("create-recording");
        await page.Locator("#voice-stop").ClickAsync();
        await VoiceTests.UntilAsync(app, "document.querySelector('#voice-card') === null || document.querySelector('#voice-error') !== null", 120);
        Assert.Equal("", string.Join(' ', await page.Locator("#voice-error").AllInnerTextsAsync()));
        await Assertions.Expect(page.Locator("#create-voice option:checked")).ToHaveTextAsync("Michael");
        await DownloadAsync("#create-needs");
        await MakeAsync(Words, 3);
        await MakeAsync("Good night, and sleep well.", 4);
        await app.ShotAsync("create-own-voice");
        await page.Locator("#create-text").FillAsync(Talk);
        await page.GetByLabel("Voice of Ben", new() { Exact = true }).SelectOptionAsync(new SelectOptionValue { Label = "Michael" }); // the recorded one comes first
        await MakeAsync(Talk, 5);
        await Assertions.Expect(page.Locator(".made .made-foot .note").First).ToContainTextAsync("The voices of Ann and Ben");

        await page.EvaluateAsync("saying = document.querySelectorAll('.made[data-kind=speech] audio')[2].src; window.said = false; 0"); // it still says so from the first time
        await page.EvaluateAsync("location.hash = '#/'");
        await page.Locator("#dictate").ClickAsync();
        await VoiceTests.UntilAsync(app, "window.said === true", 60);
        await page.Locator("#dictate-done").ClickAsync();
        await VoiceTests.UntilAsync(app, "document.querySelector('.composer textarea').value !== ''", 120);
        var heard = await page.Locator(".composer textarea").InputValueAsync();
        output.WriteLine("heard: " + heard);
        static string[] Plain(string text) => Regex.Replace(text.ToLowerInvariant(), "[^a-z ]", "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        Assert.InRange(Plain(Words).Except(Plain(heard)).Count(), 0, 2); // the model that listens is a small one
        app.AssertClean();
    }

    /// <summary>With a real model on a real chip (BRAINSPAWN_PAINTER, by default SD-Turbo): two pictures from the same seed, and the user goes elsewhere meanwhile.</summary>
    [RealChipFact]
    public async Task A_picture_is_drawn_in_the_browser()
    {
        var painter = Environment.GetEnvironmentVariable("BRAINSPAWN_PAINTER") is { Length: > 0 } name ? name : "sd-turbo";
        await using var app = await AppRig.OpenOnDiskAsync(site);
        var page = app.Page;
        await page.EvaluateAsync("location.hash = '#/create'");
        var clock = System.Diagnostics.Stopwatch.StartNew();
        await page.Locator($"#create-needs [data-model='{painter}']").GetByText("Download", new() { Exact = true }).ClickAsync();
        await VoiceTests.UntilAsync(app, "document.querySelector('#create-needs') === null || document.querySelector('#create-needs [role=alert]') !== null", 1500);
        Assert.Equal("", string.Join(' ', await page.Locator("#create-needs [role=alert]").AllInnerTextsAsync())); // it says why it cannot be downloaded
        output.WriteLine($"{painter}: here after {clock.Elapsed.TotalSeconds:0} s");
        await page.Locator("#create-words").FillAsync("A photo of a red fox in the snow, in the light of early morning.");
        await page.GetByText("Make the same picture again").ClickAsync();
        await page.Locator("#create-seed").FillAsync("7");
        clock.Restart();
        await page.Locator("#create-start").ClickAsync();
        await VoiceTests.UntilAsync(app, "document.querySelectorAll('.made').length === 1 && !document.querySelector('#making') || document.querySelector('#making [role=alert]') !== null", 600);
        Assert.Equal("", string.Join(' ', await page.Locator("#making [role=alert]").AllInnerTextsAsync()));
        output.WriteLine($"the first after {clock.Elapsed.TotalSeconds:0} s");
        await app.ShotAsync($"create-{painter}");
        await page.Locator("#create-words").FillAsync("A photo of a red fox in the snow, in the light of early morning.");
        await page.Locator("#create-seed").FillAsync("7");
        clock.Restart();
        await page.Locator("#create-start").ClickAsync();
        await page.EvaluateAsync("location.hash = '#/library'");
        await VoiceTests.UntilAsync(app, "document.querySelectorAll('.made').length === 2 && !document.querySelector('#making')", 600);
        output.WriteLine($"the second after {clock.Elapsed.TotalSeconds:0} s");
        await app.ShotAsync($"library-{painter}");
        if (painter == "flux2-klein")
        {
            // The same fox somewhere else: the picture goes in with the words.
            await page.Locator(".made").First.GetByLabel("Change this picture").ClickAsync();
            await page.Locator("#create-words").FillAsync("The same fox sits on green grass in summer, with yellow flowers around it.");
            await page.GetByText("Make the same picture again").ClickAsync();
            await page.Locator("#create-seed").FillAsync("7");
            clock.Restart();
            await page.Locator("#create-start").ClickAsync();
            await page.EvaluateAsync("location.hash = '#/library'");
            await VoiceTests.UntilAsync(app, "document.querySelectorAll('.made').length === 3 && !document.querySelector('#making') || document.querySelector('#making [role=alert]') !== null", 900);
            Assert.Equal("", string.Join(' ', await page.Locator("#making [role=alert]").AllInnerTextsAsync()));
            output.WriteLine($"changed after {clock.Elapsed.TotalSeconds:0} s");
            await app.ShotAsync($"library-{painter}-changed");

            // One of the user's, with an odd width: rows of pixels that do not end where a chip would like it.
            var ball = Convert.FromBase64String(await page.EvaluateAsync<string>("""
                async () => {
                    const [w, h] = [333, 250], canvas = new OffscreenCanvas(w, h), data = new ImageData(w, h);
                    for (let y = 0, i = 0; y < h; y++) for (let x = 0; x < w; x++, i += 4)
                        data.data.set((x - 120) ** 2 + (y - 130) ** 2 < 4900 ? [200, 30 + y / 4, 20, 255] : [x / 3, 120 + y / 3, 230, 255], i);
                    canvas.getContext('2d').putImageData(data, 0, 0);
                    return btoa(String.fromCharCode(...new Uint8Array(await (await canvas.convertToBlob()).arrayBuffer())));
                }
                """));
            await page.EvaluateAsync("location.hash = '#/create'");
            await page.Locator("#create-bring").SetInputFilesAsync(new FilePayload { Name = "A red ball.png", MimeType = "image/png", Buffer = ball });
            await Assertions.Expect(page.Locator("#create-from .source")).ToHaveCountAsync(1);
            await page.WaitForFunctionAsync("document.querySelector('#create-from img')?.naturalWidth === 333");
            await page.Locator("#create-size").SelectOptionAsync("512x512");
            await page.Locator("#create-words").FillAsync("The red ball lies on a sandy beach, with the sea behind it.");
            await page.GetByText("Make the same picture again").ClickAsync();
            await page.Locator("#create-seed").FillAsync("7");
            clock.Restart();
            await page.Locator("#create-start").ClickAsync();
            await page.EvaluateAsync("location.hash = '#/library'");
            await VoiceTests.UntilAsync(app, "document.querySelectorAll('.made').length === 5 && !document.querySelector('#making') || document.querySelector('#making [role=alert]') !== null", 900);
            Assert.Equal("", string.Join(' ', await page.Locator("#making [role=alert]").AllInnerTextsAsync()));
            output.WriteLine($"the ball after {clock.Elapsed.TotalSeconds:0} s");
            await app.ShotAsync($"library-{painter}-ball");
        }
        var pictures = await page.EvaluateAsync<string[]>("""
            async () => {
                const all = [];
                for (const picture of [...document.querySelectorAll('.made img')].reverse()) {
                    const file = new Uint8Array(await (await fetch(picture.src)).arrayBuffer());
                    let text = '';
                    for (let i = 0; i < file.length; i += 32768) text += String.fromCharCode(...file.subarray(i, i + 32768));
                    all.push(btoa(text));
                }
                return all;
            }
            """);
        Assert.Equal(pictures[0], pictures[1]);
        var file = Convert.FromBase64String(pictures[0]);
        Assert.Equal([0x89, 0x50, 0x4E, 0x47], file[..4]);
        Assert.True(file.Length > 200_000, $"{file.Length} bytes are no photo of 512 x 512."); // one colour alone would take a few
        if (Environment.GetEnvironmentVariable("BRAINSPAWN_SHOTS") is { Length: > 0 } shots)
        {
            await File.WriteAllBytesAsync(Path.Combine(shots, $"fox-{painter}.png"), file);
            if (pictures.Length > 2) await File.WriteAllBytesAsync(Path.Combine(shots, $"fox-{painter}-changed.png"), Convert.FromBase64String(pictures[2]));
            if (pictures.Length > 4) await File.WriteAllBytesAsync(Path.Combine(shots, $"ball-{painter}.png"), Convert.FromBase64String(pictures[4]));
        }
        if (pictures.Length > 2) Assert.NotEqual(pictures[0], pictures[2]);
        app.AssertClean();
    }
}
