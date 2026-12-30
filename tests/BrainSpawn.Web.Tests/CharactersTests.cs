using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Playwright;

namespace BrainSpawn.Web.Tests;

/// <summary>Characters: imported or written, with a picture, greetings and what they know.</summary>
public class CharactersTests(Site site, Xunit.Abstractions.ITestOutputHelper output) : IClassFixture<Site>
{
    const string Toy = "tinystories:260k";
    static readonly LocatorAssertionsToBeVisibleOptions Slow = new() { Timeout = 180_000 };

    const string Mira = """
        { "spec": "chara_card_v2", "spec_version": "2.0", "data": { "name": "Mira", "description": "{{char}} keeps the lighthouse on the cliff and has not seen {{user}} before.", "personality": "calm", "scenario": "A stormy evening.",
          "first_mes": "Come in, {{user}}, *quickly*!", "alternate_greetings": ["Who is out there?"], "mes_example": "", "system_prompt": "", "post_history_instructions": "", "creator_notes": "For rainy days", "creator": "Ann", "tags": [],
          "character_book": { "entries": [ { "keys": ["cat"], "content": "Mira's cat is called Pepper.", "enabled": true, "insertion_order": 1 } ] } } }
        """;

    /// <summary>A real picture with a character in its text, as websites have them. Drawn by the browser, and the text is put behind the first part of the file.</summary>
    static async Task<byte[]> CardAsync(IPage page, string json)
    {
        var drawn = Convert.FromBase64String(await page.EvaluateAsync<string>("() => { const c = document.createElement('canvas'); c.width = 400; c.height = 600; const d = c.getContext('2d'); const g = d.createLinearGradient(0, 0, 0, 600); g.addColorStop(0, '#24476b'); g.addColorStop(1, '#e8a35c'); d.fillStyle = g; d.fillRect(0, 0, 400, 600); d.fillStyle = '#f4e3d0'; d.beginPath(); d.arc(200, 200, 90, 0, 7); d.fill(); d.fillStyle = '#31425a'; d.fillRect(90, 310, 220, 290); return c.toDataURL('image/png').split(',')[1]; }"));
        byte[] data = [.. "tEXtchara\0"u8, .. Encoding.ASCII.GetBytes(Convert.ToBase64String(Encoding.UTF8.GetBytes(json)))];
        const int Head = 8 + 25; // the mark of a PNG file and its first part
        return [.. drawn[..Head], .. BigEndian((uint)data.Length - 4), .. data, .. BigEndian(~data.Aggregate(~0u, (sum, one) => Enumerable.Range(0, 8).Aggregate(sum ^ one, (s, _) => (s & 1) != 0 ? s >> 1 ^ 0xEDB88320 : s >> 1))), .. drawn[Head..]];
        static byte[] BigEndian(uint n) => [(byte)(n >> 24), (byte)(n >> 16), (byte)(n >> 8), (byte)n];
    }

    static async Task ImportAsync(IPage page, params FilePayload[] files) => await page.Locator("#character-files").SetInputFilesAsync(files);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_card_is_imported_greets_and_answers(bool phone)
    {
        await using var app = await AppRig.OpenAsync(site, "characters", phone ? ColorScheme.Light : ColorScheme.Dark, phone ? 390 : 1280, phone ? 780 : 860, phone);
        var page = app.Page;
        await Assertions.Expect(page.Locator("#no-characters")).ToBeVisibleAsync();
        await page.Locator("#me summary").ClickAsync();
        await page.Locator("#my-name").FillAsync("Sam");
        await page.Locator("#my-name").PressAsync("Tab");
        await ImportAsync(page, new() { Name = "mira.png", MimeType = "image/png", Buffer = await CardAsync(page, Mira) }, new() { Name = "holiday.png", MimeType = "image/png", Buffer = (await CardAsync(page, "{}")) }, new() { Name = "notes.json", MimeType = "application/json", Buffer = Encoding.UTF8.GetBytes("[1, 2]") });
        var card = page.Locator("[data-character='Mira']");
        await Assertions.Expect(card).ToContainTextAsync("Mira keeps the lighthouse");
        await Assertions.Expect(page.Locator("#characters [role=alert]")).ToHaveTextAsync([new Regex("^holiday.png couldn't be imported"), new Regex("^notes.json couldn't be imported")]);
        Assert.True(await card.Locator("img.portrait").EvaluateAsync<bool>("i => i.decode().then(() => i.naturalWidth > 100 && Math.max(i.naturalWidth, i.naturalHeight) <= 512)"));
        await app.ShotAsync($"characters-{(phone ? "phone" : "desktop")}");
        await page.EvaluateAsync("location.hash = '#/assistants'");
        await Assertions.Expect(page.Locator("#assistants")).ToHaveAttributeAsync("data-looked", "yes");
        await Assertions.Expect(page.Locator(".person")).ToHaveCountAsync(0); // characters have their own page
        await page.EvaluateAsync("location.hash = '#/characters'");

        await card.GetByRole(AriaRole.Button, new() { Name = "Chat with Mira" }).ClickAsync();
        var said = page.Locator(".message.assistant .prose");
        await Assertions.Expect(said).ToHaveTextAsync("Come in, Sam, quickly!");
        await Assertions.Expect(page.Locator("#again")).ToHaveCountAsync(0); // nobody has asked anything
        await app.ShotAsync($"character-greets-{(phone ? "phone" : "desktop")}");
        await page.GetByRole(AriaRole.Button, new() { Name = "Later version" }).ClickAsync();
        await Assertions.Expect(said).ToHaveTextAsync("Who is out there?");
        await Assertions.Expect(page.Locator(".chats .item")).ToHaveCountAsync(0); // a chat in which nothing was said is not kept

        await page.Locator("#model").SelectOptionAsync(Toy);
        await page.Locator("#composer").FillAsync("It is only me");
        await page.Locator("#composer").PressAsync("Enter");
        await page.Locator("#agree").ClickAsync();
        await Assertions.Expect(page.Locator("#again")).ToBeVisibleAsync(Slow);
        await Assertions.Expect(said).ToHaveCountAsync(2);
        await app.ReloadAsync();
        if (phone) await page.Locator("[aria-label='Open the menu']").ClickAsync();
        await Assertions.Expect(page.Locator(".chats .item a img.avatar")).ToHaveCountAsync(1);
        await Assertions.Expect(page.Locator(".chats .item a")).ToHaveTextAsync("It is only me"); // not the greeting, which all of its chats share
        await page.Locator(".chats .item a").ClickAsync();
        await Assertions.Expect(said).ToHaveCountAsync(2);
        await Assertions.Expect(said.First).ToHaveTextAsync("Who is out there?");
        app.AssertClean();
    }

    [Fact]
    public async Task One_is_written_changed_saved_as_a_file_and_deleted()
    {
        await using var app = await AppRig.OpenAsync(site, "characters", ColorScheme.Dark, 1280, 860, false);
        var (page, save) = (app.Page, app.Page.Locator("#character-save"));
        await page.Locator("#new-character").ClickAsync();
        await Assertions.Expect(save).ToBeDisabledAsync();
        await page.Locator("#character-name").FillAsync("Bo <b>");
        await page.Locator("#character-description").FillAsync("{{char}} sells maps.");
        await page.Locator("#greetings textarea").FillAsync("Maps! Maps!");
        await page.Locator("#add-greeting").ClickAsync();
        await page.Locator("#greetings textarea").Nth(1).FillAsync("Lost, {{user}}?");
        await page.Locator("#add-lore").ClickAsync();
        await page.Locator(".lore textarea").FillAsync("The bridge is closed.");
        await app.ShotAsync("character-new");
        await save.ClickAsync();
        await Assertions.Expect(page.Locator("#character [role=alert]")).ToContainTextAsync("needs a word that brings it up"); // it would never be told
        await page.Locator(".lore input").First.FillAsync("bridge, river ,");
        await save.ClickAsync();
        await Assertions.Expect(page.Locator("[data-character='Bo <b>']")).ToContainTextAsync("Bo <b> sells maps.");
        await app.ReloadAsync();

        await page.GetByRole(AriaRole.Link, new() { Name = "Edit Bo <b>" }).ClickAsync();
        await Assertions.Expect(page.Locator(".lore input").First).ToHaveValueAsync("bridge, river");
        await page.GetByRole(AriaRole.Button, new() { Name = "Remove greeting 1" }).ClickAsync();
        await Assertions.Expect(page.Locator("#greetings textarea")).ToHaveValueAsync("Lost, {{user}}?");
        await page.Locator("#character-picture").SetInputFilesAsync(new FilePayload { Name = "bo.png", MimeType = "image/png", Buffer = await CardAsync(page, "{}") });
        await Assertions.Expect(page.Locator("#character-form img.avatar")).ToBeVisibleAsync();
        var file = await page.RunAndWaitForDownloadAsync(() => page.Locator("#character-export").ClickAsync());
        Assert.Equal("Bo  b.png", file.SuggestedFilename);
        await save.ClickAsync();
        var card = page.Locator("[data-character='Bo <b>']");
        await Assertions.Expect(card.Locator("img.portrait")).ToBeVisibleAsync();

        await DeleteAsync();
        await ImportAsync(page, new FilePayload { Name = "again.png", MimeType = "image/png", Buffer = await File.ReadAllBytesAsync(await file.PathAsync()) });
        await Assertions.Expect(card.Locator("img.portrait")).ToBeVisibleAsync(); // it is all in one file
        await card.GetByRole(AriaRole.Link).ClickAsync();
        await Assertions.Expect(page.Locator("#greetings textarea")).ToHaveValueAsync("Lost, {{user}}?");
        await Assertions.Expect(page.Locator(".lore textarea")).ToHaveValueAsync("The bridge is closed.");
        await page.EvaluateAsync("location.hash = '#/characters'");
        await DeleteAsync();
        await page.EvaluateAsync("location.hash = '#/characters/nobody'");
        await Assertions.Expect(page.Locator("#character")).ToContainTextAsync("This character isn't on this device");
        app.AssertClean();

        async Task DeleteAsync()
        {
            await card.GetByRole(AriaRole.Link).ClickAsync();
            await page.Locator("#character-delete").ClickAsync();
            await page.Locator("#delete-agree").ClickAsync();
            await Assertions.Expect(page.Locator("#no-characters")).ToBeVisibleAsync();
        }
    }

    [Fact]
    public async Task The_user_can_be_several_people()
    {
        await using var app = await AppRig.OpenAsync(site, "characters", ColorScheme.Dark, 1280, 860, false);
        var (page, name, about) = (app.Page, app.Page.Locator("#my-name"), app.Page.Locator("#about-me"));
        await ImportAsync(page, new FilePayload { Name = "mira.json", MimeType = "application/json", Buffer = Encoding.UTF8.GetBytes(Mira) });
        await page.Locator("#me summary").ClickAsync();
        await Assertions.Expect(page.Locator("#me-now")).ToHaveCountAsync(0);
        await name.FillAsync("Sam");
        await about.FillAsync("A sailor.");
        await page.Locator("#add-me").ClickAsync();
        await Assertions.Expect(name).ToHaveValueAsync("");
        await Assertions.Expect(about).ToHaveValueAsync("");
        await name.FillAsync("Doctor Lee");
        await name.PressAsync("Tab");
        await Assertions.Expect(page.Locator("#me-now option")).ToHaveTextAsync(["Sam", "Doctor Lee"]);
        await app.ShotAsync("character-me");
        await app.ReloadAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Chat with Mira" }).ClickAsync();
        await Assertions.Expect(page.Locator(".message.assistant .prose")).ToHaveTextAsync("Come in, Doctor Lee, quickly!");
        await page.GoBackAsync();
        await page.Locator("#me summary").ClickAsync();
        await page.Locator("#me-now").SelectOptionAsync("0");
        await Assertions.Expect(about).ToHaveValueAsync("A sailor.");
        await page.Locator("#remove-me").ClickAsync();
        await Assertions.Expect(name).ToHaveValueAsync("Doctor Lee");
        await Assertions.Expect(page.Locator("#me-now")).ToHaveCountAsync(0);
        app.AssertClean();
    }

    /// <summary>With a real model: what a character is and knows reaches it. The name of the cat is told only when the chat comes to the cat.</summary>
    [RealChipFact]
    public async Task A_real_model_knows_who_it_is_and_what_it_knows()
    {
        const string Real = "qwen3:0.6b-q8_0";
        await using var app = await AppRig.OpenOnDiskAsync(site);
        var page = app.Page;
        await page.EvaluateAsync("location.hash = '#/characters'");
        await ImportAsync(page, new FilePayload { Name = "mira.json", MimeType = "application/json", Buffer = Encoding.UTF8.GetBytes(Mira) });
        await page.GetByRole(AriaRole.Link, new() { Name = "Edit Mira" }).ClickAsync();
        await page.Locator("#character-form > details").First.Locator("> summary").ClickAsync();
        await page.Locator("#temperature").FillAsync("0");
        await page.Locator("#character-save").ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Chat with Mira" }).ClickAsync();
        await page.Locator("#model").SelectOptionAsync(Real);
        if (await page.Locator("#think").GetAttributeAsync("aria-pressed") == "true") await page.Locator("#think").ClickAsync();
        Assert.Contains("Mira", await AskAsync("What is your name?", 2, agree: true));
        Assert.Contains("Pepper", await AskAsync("What is your cat called?", 3));
        app.AssertClean();

        async Task<string> AskAsync(string question, int answers, bool agree = false)
        {
            await page.Locator("#composer").FillAsync(question);
            await page.Locator("#composer").PressAsync("Enter");
            if (agree) await page.Locator("#agree").ClickAsync();
            await VoiceTests.UntilAsync(app, $"document.querySelectorAll('.message.assistant:not(.writing) .under').length === {answers} || document.querySelector('#chat-error') !== null", 300);
            var answer = await page.Locator(".message.assistant .prose").Last.InnerTextAsync();
            output.WriteLine($"{question} \"{answer}\" {await page.Locator(".message.assistant .under").Last.InnerTextAsync()}");
            return answer;
        }
    }
}
