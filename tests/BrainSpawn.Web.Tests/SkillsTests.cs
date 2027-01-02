using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Playwright;

namespace BrainSpawn.Web.Tests;

/// <summary>What the user teaches models once and chooses with "/" in a chat.</summary>
public class SkillsTests(Site site) : IClassFixture<Site>
{
    static readonly LocatorAssertionsToBeVisibleOptions Slow = new() { Timeout = 180_000 };

    static string Skill(string name, string about, string text) => $"---\nname: {name}\ndescription: {about}\nlicense: MIT\n---\n\n{text}\n";
    static FilePayload File(string name, byte[] content) => new() { Name = name, MimeType = "application/octet-stream", Buffer = content };

    static byte[] Zip(params (string Name, string Text)[] files)
    {
        using var whole = new MemoryStream();
        using (var zip = new ZipArchive(whole, ZipArchiveMode.Create, true))
            foreach (var (name, text) in files) { using var entry = new StreamWriter(zip.CreateEntry(name).Open()); entry.Write(text); }
        return whole.ToArray();
    }

    static Task GoAsync(IPage page, string hash) => page.EvaluateAsync("h => { location.hash = h; }", hash);
    static async Task ReadyAsync(IPage page) => await Assertions.Expect(page.Locator("#skills")).ToHaveAttributeAsync("data-looked", "yes", new() { Timeout = 60_000 });

    static async Task WriteAsync(IPage page, string name, string about, string text)
    {
        await GoAsync(page, "#/skills/new");
        await page.Locator("#skill-name").FillAsync(name);
        await page.Locator("#skill-about").FillAsync(about);
        await page.Locator("#skill-text").FillAsync(text);
        await page.Locator("#skill-save").ClickAsync();
    }

    static async Task<string> AnswerAsync(IPage page, Func<Task> ask)
    {
        var again = page.Locator("#again");
        await ask();
        await Assertions.Expect(again).ToHaveCountAsync(0);
        await Assertions.Expect(again).ToBeVisibleAsync(Slow);
        return await page.Locator(".message.assistant .prose").Last.InnerTextAsync();
    }

    static async Task ToyAsync(IPage page)
    {
        await page.Locator("#model").SelectOptionAsync("tinystories:260k", new() { Timeout = 60_000 });
        await page.Locator("#chat-settings-button").ClickAsync();
        await page.Locator("#temperature").FillAsync("0");
        await page.Locator("#chat-settings-button").ClickAsync();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task They_are_written_changed_switched_off_and_deleted(bool phone)
    {
        await using var app = await AppRig.OpenAsync(site, "skills", phone ? ColorScheme.Light : ColorScheme.Dark, phone ? 360 : 1280, phone ? 740 : 860, phone);
        var (page, look) = (app.Page, phone ? "phone" : "desktop");
        await ReadyAsync(page);
        await Assertions.Expect(page.Locator("#no-skills")).ToBeVisibleAsync();
        await app.ShotAsync("skills-none-" + look);
        await page.Locator("#skill-new").ClickAsync();
        await page.Locator("#skill-name").FillAsync("Release Notes!");
        await Assertions.Expect(page.Locator("#skill-called")).ToHaveTextAsync("In a chat, type /release-notes");
        await page.Locator("#skill-save").ClickAsync();
        await Assertions.Expect(page.Locator("#skill-error")).ToContainTextAsync("The description is missing.");
        await page.Locator("#skill-about").FillAsync("Writes release notes from a list of changes.");
        await page.Locator("#skill-text").FillAsync("Group the changes under New, Better and Fixed.");
        await app.ShotAsync("skill-new-" + look);
        Assert.True(await page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= innerWidth"));
        await page.Locator("#skill-save").ClickAsync();
        await Assertions.Expect(page.Locator("#my-skills [data-skill='release-notes']")).ToContainTextAsync("Release notes");

        await WriteAsync(page, "release notes", "Another one.", "Do it.");
        await Assertions.Expect(page.Locator("#skill-error")).ToContainTextAsync("You already have a skill called \"release-notes\".");
        await page.Locator("#skill-name").FillAsync("Kind reply");
        await page.Locator("#skill-save").ClickAsync();
        await Assertions.Expect(page.Locator("#my-skills [data-skill]")).ToHaveCountAsync(2);
        await page.Locator("[data-skill='kind-reply'] input").UncheckAsync();
        await app.ShotAsync("skills-" + look);
        Assert.True(await page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= innerWidth"));

        for (var i = 0; i < 100 && !await page.EvaluateAsync<bool>("""
            async () => {
                try { for await (const file of (await (await navigator.storage.getDirectory()).getDirectoryHandle('skills')).values()) if (/"on":false/.test(await (await file.getFile()).text())) return true; } catch { }
                return false;
            }
            """); i++) await Task.Delay(100); // a click is stored a moment later, and no user reloads that fast
        await app.ReloadAsync();
        await ReadyAsync(page);
        await Assertions.Expect(page.Locator("[data-skill='kind-reply'] input")).Not.ToBeCheckedAsync();
        await Assertions.Expect(page.Locator("[data-skill='release-notes'] input")).ToBeCheckedAsync();
        await page.GetByRole(AriaRole.Link, new() { Name = "Edit Release notes" }).ClickAsync();
        await Assertions.Expect(page.Locator("#skill-text")).ToHaveValueAsync("Group the changes under New, Better and Fixed.");
        await Assertions.Expect(page.Locator("#skill-save")).ToBeDisabledAsync();
        await page.Locator("#skill-text").FillAsync("Only what users notice.");
        await page.Locator("#skill-save").ClickAsync();
        await Assertions.Expect(page.Locator("#skill-save")).ToHaveTextAsync("Saved");
        var saved = await page.RunAndWaitForDownloadAsync(() => page.Locator("#skill-export").ClickAsync());
        Assert.Equal("SKILL.md", saved.SuggestedFilename);
        Assert.Equal("---\nname: release-notes\ndescription: \"Writes release notes from a list of changes.\"\n---\n\nOnly what users notice.\n", await System.IO.File.ReadAllTextAsync(await saved.PathAsync()));

        await page.Locator("#skill-delete").ClickAsync();
        await page.Locator("#skill-delete-agree").ClickAsync();
        await Assertions.Expect(page.Locator("#my-skills [data-skill]")).ToHaveCountAsync(1);
        await app.ReloadAsync();
        await ReadyAsync(page);
        await Assertions.Expect(page.Locator("#my-skills [data-skill]")).ToHaveCountAsync(1);
        app.AssertClean();
    }

    [Fact]
    public async Task Those_of_other_programs_come_in_only_after_they_were_shown()
    {
        await using var app = await AppRig.OpenAsync(site, "skills");
        var page = app.Page;
        await ReadyAsync(page);
        async Task ImportAsync(string name, byte[] content) => await page.Locator("#skill-import").SetInputFilesAsync(File(name, content));
        await ImportAsync("notes.md", "Hello"u8.ToArray());
        await Assertions.Expect(page.Locator("#skill-problem")).ToContainTextAsync("begins with a line of three hyphens");
        await ImportAsync("evil.zip", Zip(("a/SKILL.md", Skill("a", "b", "c")), ("../evil.md", "x")));
        await Assertions.Expect(page.Locator("#skill-problem")).ToContainTextAsync("Nothing was imported");

        await ImportAsync("skills.zip", Zip(("skills/pdf/SKILL.md", Skill("pdf-forms", "Fills forms.", "Look at the form first. <b>bold</b>")), ("skills/pdf/scripts/fill.py", "print(1)"), ("skills/pdf/more.md", "More"), ("skills/notes/SKILL.md", Skill("notes", "Takes notes.", "Write short lines."))));
        await Assertions.Expect(page.Locator("#skill-problem")).ToHaveCountAsync(0);
        await Assertions.Expect(page.Locator("#skill-found [data-found]")).ToHaveCountAsync(2);
        await Assertions.Expect(page.Locator("[data-found='pdf-forms']")).ToContainTextAsync("Comes with 2 other files. Models get what fits your question from 1 of them. Its scripts aren't run.");
        await page.Locator("[data-found='pdf-forms'] summary").ClickAsync();
        await Assertions.Expect(page.Locator("[data-found='pdf-forms'] .prose")).ToHaveTextAsync("Look at the form first. <b>bold</b>"); // as it is, and not as HTML
        await Assertions.Expect(page.Locator("#my-skills")).ToHaveCountAsync(0); // nothing by itself
        await app.ShotAsync("skills-import");
        await page.GetByRole(AriaRole.Button, new() { Name = "Add Pdf forms" }).ClickAsync();
        await Assertions.Expect(page.Locator("#skill-found [data-found]")).ToHaveCountAsync(1);
        await page.Locator("#skill-found-close").ClickAsync();
        await Assertions.Expect(page.Locator("#my-skills [data-skill]")).ToHaveCountAsync(1);

        await ImportAsync("SKILL.md", Encoding.UTF8.GetBytes(Skill("pdf-forms", "Fills forms better.", "New words.")));
        await page.GetByRole(AriaRole.Button, new() { Name = "Replace Pdf forms" }).ClickAsync();
        await Assertions.Expect(page.Locator("#skill-found")).ToHaveCountAsync(0);
        await Assertions.Expect(page.Locator("#my-skills [data-skill]")).ToHaveCountAsync(1);
        await Assertions.Expect(page.Locator("[data-skill='pdf-forms']")).ToContainTextAsync("Fills forms better.");
        app.AssertClean();
    }

    /// <summary>At temperature 0 the same words in give the same words out, so the answers show what the model was told.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task One_is_chosen_in_a_chat_and_counts_for_that_question(bool phone)
    {
        const string Question = "Tell me about a dog";
        await using var app = await AppRig.OpenAsync(site, "skills", phone ? ColorScheme.Light : ColorScheme.Dark, phone ? 360 : 1280, phone ? 740 : 860, phone);
        var (page, look) = (app.Page, phone ? "phone" : "desktop");
        await ReadyAsync(page);
        await WriteAsync(page, "sea-story", "Tells stories about the sea.", "The dog is called Max. Max likes the sea.");
        await Assertions.Expect(page.Locator("#my-skills [data-skill]")).ToHaveCountAsync(1);
        await WriteAsync(page, "short-answer", "Answers in one sentence.", "Be brief.");
        await Assertions.Expect(page.Locator("#my-skills [data-skill]")).ToHaveCountAsync(2);
        await WriteAsync(page, "sleeping", "Switched off.", "Sleep.");
        await page.Locator("[data-skill='sleeping'] input").UncheckAsync();
        await GoAsync(page, "#/");
        await ToyAsync(page);
        var box = page.Locator("#composer");
        async Task PlainAsync() { await box.FillAsync(Question); await box.PressAsync("Enter"); }
        var plain = await AnswerAsync(page, async () => { await PlainAsync(); await page.Locator("#agree").ClickAsync(); });

        if (phone) await page.Locator(".topbar .only-small").ClickAsync();
        await page.Locator(".sidebar .item[href='#/']").First.ClickAsync();
        await Assertions.Expect(page.Locator(".message")).ToHaveCountAsync(0);
        await box.FillAsync("/");
        await Assertions.Expect(page.Locator("#skill-options li")).ToHaveCountAsync(2); // without the one that is switched off
        await app.ShotAsync("skill-menu-" + look);
        await Assertions.Expect(box).ToHaveAttributeAsync("aria-activedescendant", "skill-option-0");
        await box.PressAsync("ArrowDown");
        await Assertions.Expect(page.Locator("#skill-options [aria-selected=true]")).ToHaveAttributeAsync("data-option", "short-answer");
        await Assertions.Expect(box).ToHaveAttributeAsync("aria-activedescendant", "skill-option-1");
        await box.PressAsync("Escape");
        await Assertions.Expect(page.Locator("#skill-menu")).ToHaveCountAsync(0);
        await box.FillAsync("");
        await box.FillAsync("/sea");
        await Assertions.Expect(page.Locator("#skill-options li")).ToHaveCountAsync(1);
        await box.PressAsync("Enter"); // chooses, and sends nothing
        await Assertions.Expect(page.Locator("#skill-chosen")).ToContainTextAsync("Sea story");
        await Assertions.Expect(box).ToHaveValueAsync("");
        await Assertions.Expect(box).ToBeFocusedAsync();
        Assert.Equal(0, await page.Locator(".message").CountAsync());
        await app.ShotAsync("skill-chosen-" + look);
        var with = await AnswerAsync(page, PlainAsync);
        Assert.NotEqual(plain, with);
        await Assertions.Expect(page.Locator("#skill-chosen")).ToHaveCountAsync(0); // it counted for that question
        await Assertions.Expect(page.Locator(".message.user .bubble")).ToHaveTextAsync(Question);
        await Assertions.Expect(page.Locator("[data-with='sea-story'] summary")).ToHaveTextAsync("With the skill Sea story");
        await page.Locator("[data-with='sea-story'] summary").ClickAsync();
        await Assertions.Expect(page.Locator("[data-with='sea-story'] .prose")).ToHaveTextAsync("The dog is called Max. Max likes the sea.");
        await app.ShotAsync("skill-used-" + look);
        Assert.True(await page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= innerWidth"));
        Assert.Equal(with, await AnswerAsync(page, () => page.Locator("#again").ClickAsync()));

        // The question keeps its skill when it is edited, and after a restart, also when the skill is gone.
        await GoAsync(page, "#/skills");
        await page.GetByRole(AriaRole.Link, new() { Name = "Edit Sea story" }).ClickAsync();
        await page.Locator("#skill-delete").ClickAsync();
        await page.Locator("#skill-delete-agree").ClickAsync();
        await Assertions.Expect(page.Locator("#my-skills [data-skill]")).ToHaveCountAsync(2);
        await app.ReloadAsync();
        await ReadyAsync(page);
        if (phone) await page.Locator(".topbar .only-small").ClickAsync();
        await page.Locator(".chats a").First.ClickAsync();
        await Assertions.Expect(page.Locator("[data-with='sea-story']")).ToHaveCountAsync(1);
        await page.Locator(".edit-button").ClickAsync();
        Assert.Equal(with, await AnswerAsync(page, () => page.Locator("#edit-send").ClickAsync()));
        await Assertions.Expect(page.Locator("[data-with='sea-story']")).ToHaveCountAsync(1);
        app.AssertClean();
    }

    [Fact]
    public async Task Its_name_can_be_typed_or_pasted_before_the_question()
    {
        await using var app = await AppRig.OpenAsync(site, "skills");
        var page = app.Page;
        await ReadyAsync(page);
        await WriteAsync(page, "short-answer", "Answers in one sentence.", "Be brief.");
        await Assertions.Expect(page.Locator("#my-skills [data-skill]")).ToHaveCountAsync(1);
        await GoAsync(page, "#/");
        var box = page.Locator("#composer");
        await box.PressSequentiallyAsync("/short-answer Why");
        await Assertions.Expect(page.Locator("#skill-chosen")).ToContainTextAsync("Short answer");
        await Assertions.Expect(box).ToHaveValueAsync("Why");
        await page.Locator("#skill-chosen button").ClickAsync();
        await Assertions.Expect(page.Locator("#skill-chosen")).ToHaveCountAsync(0);
        await box.FillAsync("/short-answer Two\nlines");
        await Assertions.Expect(box).ToHaveValueAsync("Two\nlines");
        await Assertions.Expect(page.Locator("#skill-chosen")).ToBeVisibleAsync();
        await page.Locator("#skill-chosen button").ClickAsync();
        await box.FillAsync("/usr/bin is a folder"); // not everything with a "/" is one
        await Assertions.Expect(box).ToHaveValueAsync("/usr/bin is a folder");
        await Assertions.Expect(page.Locator("#skill-menu")).ToHaveCountAsync(0);
        await Assertions.Expect(page.Locator("#skill-chosen")).ToHaveCountAsync(0);
        await box.FillAsync("/nothing");
        await Assertions.Expect(page.Locator("#skill-menu")).ToContainTextAsync("No skill like that.");
        app.AssertClean();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_assistant_has_those_that_were_chosen_for_it(bool phone)
    {
        await using var app = await AppRig.OpenAsync(site, "skills", phone ? ColorScheme.Light : ColorScheme.Dark, phone ? 360 : 1280, phone ? 740 : 860, phone);
        var (page, look) = (app.Page, phone ? "phone" : "desktop");
        await ReadyAsync(page);
        await WriteAsync(page, "short-answer", "Answers in one sentence.", "Be brief.");
        await Assertions.Expect(page.Locator("#my-skills [data-skill]")).ToHaveCountAsync(1);
        await WriteAsync(page, "sea-story", "Tells stories about the sea.", "The dog is called Max.");
        await page.Locator("[data-skill='sea-story'] input").UncheckAsync(); // for other chats
        var (options, box) = (page.Locator("#skill-options li"), page.Locator("#composer"));

        await GoAsync(page, "#/assistants/new");
        await page.Locator("#assistant-name").FillAsync("Sailor");
        await Assertions.Expect(page.Locator("#assistant-skills")).ToContainTextAsync("All that are switched on.");
        await page.Locator("#assistant-skills input[value='sea-story']").CheckAsync();
        await Assertions.Expect(page.Locator("#assistant-skills")).ToContainTextAsync("Only these, even if they're switched off for other chats.");
        await page.Locator("#assistant-skills").ScrollIntoViewIfNeededAsync();
        await app.ShotAsync("assistant-skills-" + look);
        Assert.True(await page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= innerWidth"));
        await page.Locator("#assistant-save").ClickAsync();

        await page.GetByRole(AriaRole.Button, new() { Name = "Chat with Sailor" }).ClickAsync();
        await box.FillAsync("/");
        await Assertions.Expect(options).ToHaveCountAsync(1);
        await Assertions.Expect(options).ToHaveAttributeAsync("data-option", "sea-story");
        await box.FillAsync("/short-answer Why"); // not one of its own
        await Assertions.Expect(box).ToHaveValueAsync("/short-answer Why");
        await box.FillAsync("/sea-story Why");
        await Assertions.Expect(box).ToHaveValueAsync("Why");
        await Assertions.Expect(page.Locator("#skill-chosen")).ToContainTextAsync("Sea story");
        app.AssertClean();
    }

    /// <summary>With the real model that compares, 91 MB from Hugging Face.</summary>
    [Fact]
    public async Task The_app_chooses_a_fitting_one()
    {
        await using var app = await AppRig.OpenAsync(site, "skills");
        var page = app.Page;
        async Task ClosestAsync(string skill)
        {
            await GoAsync(page, "#/skills");
            await Assertions.Expect(page.Locator("#skill-finder")).ToHaveAttributeAsync("data-last", new Regex("^" + skill));
            await GoAsync(page, "#/");
        }
        await ReadyAsync(page);
        await Assertions.Expect(page.Locator("#skill-finder")).ToHaveCountAsync(0); // there is nothing to choose from
        await WriteAsync(page, "recipe-scaler", "Changes a cooking recipe to another number of people and converts cups and ounces to grams.", "Once there was a cook.");
        await Assertions.Expect(page.Locator("#my-skills [data-skill]")).ToHaveCountAsync(1);
        await WriteAsync(page, "travel-plan", "Plans trips day by day with trains, hotels and sights within a budget.", "Once there was a train.");
        await page.GetByRole(AriaRole.Switch, new() { Name = "Choose a fitting skill for me" }).CheckAsync();
        await page.Locator("#skill-finder [data-model='all-minilm'] button").ClickAsync();
        await Assertions.Expect(page.Locator("#skill-finder-needs")).ToHaveCountAsync(0, new() { Timeout = 180_000 });
        await Assertions.Expect(page.Locator("#skill-finder")).ToHaveAttributeAsync("data-prepared", "yes", new() { Timeout = 120_000 }); // a question does not wait for this long
        await GoAsync(page, "#/");
        await ToyAsync(page);
        var (box, with) = (page.Locator("#composer"), page.Locator("[data-with]"));
        async Task AskAsync(string question) { await box.FillAsync(question); await box.PressAsync("Enter"); }
        await AnswerAsync(page, async () => { await AskAsync("This pancake recipe is for 2 people, I need it for 7."); await page.Locator("#agree").ClickAsync(); });
        await Assertions.Expect(with).ToHaveAttributeAsync("data-with", "recipe-scaler");
        await ClosestAsync("recipe-scaler 0\\.3"); // as on a processor
        await AnswerAsync(page, async () => { await with.Locator("summary").ClickAsync(); await with.Locator("[data-plainly]").ClickAsync(); });
        await Assertions.Expect(with).ToHaveCountAsync(0);
        await AnswerAsync(page, () => AskAsync("Why is the sky blue?"));
        await Assertions.Expect(with).ToHaveCountAsync(0);
        await ClosestAsync("[a-z-]+ 0\\.[01]"); // it was looked for, and was not close enough
        app.AssertClean();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_question_gets_what_fits_it_from_the_texts_of_a_skill(bool phone)
    {
        await using var app = await AppRig.OpenAsync(site, "skills", phone ? ColorScheme.Light : ColorScheme.Dark, phone ? 360 : 1280, phone ? 740 : 860, phone);
        var (page, look) = (app.Page, phone ? "phone" : "desktop");
        await ReadyAsync(page);
        var long_ = string.Join("\n", Enumerable.Range(0, 40).Select(i => $"The animal number {i} is called pet{i}. {string.Concat(Enumerable.Repeat("It likes to play. ", 12))}"));
        await page.Locator("#skill-import").SetInputFilesAsync(File("story.zip", Zip(("story/SKILL.md", Skill("story", "Tells stories.", "Be brief.")), ("story/assets/end.md", "They were happy."), ("story/scripts/a.py", "print(1)"))));
        await page.GetByRole(AriaRole.Button, new() { Name = "Add Story" }).ClickAsync();
        await Assertions.Expect(page.Locator("#my-skills [data-skill]")).ToHaveCountAsync(1);
        await page.Locator("#skill-import").SetInputFilesAsync(File("pets.zip", Zip(("pets/SKILL.md", Skill("pets", "Knows animals.", "Be kind.")), ("pets/references/names.md", long_))));
        await page.GetByRole(AriaRole.Button, new() { Name = "Add Pets" }).ClickAsync();
        await Assertions.Expect(page.Locator("#my-skills [data-skill]")).ToHaveCountAsync(2);
        foreach (var name in new[] { "Story", "Pets" }) await page.GetByRole(AriaRole.Switch, new() { Name = name }).CheckAsync();
        await GoAsync(page, "#/");
        await ToyAsync(page);
        var (box, with) = (page.Locator("#composer"), page.Locator("[data-with]"));
        async Task AskAsync(string skill, string question)
        {
            await box.FillAsync("/" + skill);
            await box.PressAsync("Enter");
            await box.FillAsync(question);
            await box.PressAsync("Enter");
        }
        await AnswerAsync(page, async () => { await AskAsync("story", "Tell me about a dog"); await page.Locator("#agree").ClickAsync(); });
        await with.Last.Locator("summary").ClickAsync();
        await Assertions.Expect(with.Last.Locator("[data-beside]")).ToHaveCountAsync(1); // and nothing of the script
        await Assertions.Expect(with.Last.Locator("[data-beside='assets/end.md']")).ToHaveTextAsync("They were happy.");
        await Assertions.Expect(with.Last).ToContainTextAsync("The model also got all of assets/end.md");
        await app.ShotAsync($"skill-texts-{look}");

        if (phone) await page.Locator(".topbar .only-small").ClickAsync();
        await page.Locator(".sidebar .item[href='#/']").First.ClickAsync();
        await Assertions.Expect(page.Locator(".message")).ToHaveCountAsync(0);
        await AnswerAsync(page, () => AskAsync("pets", "Who is pet23?"));
        await with.Last.Locator("summary").ClickAsync();
        await Assertions.Expect(with.Last.Locator("[data-beside='references/names.md']")).ToContainTextAsync("pet23");
        await Assertions.Expect(with.Last).ToContainTextAsync("The model also got the parts of references/names.md that fit your question best");
        await app.ShotAsync($"skill-passages-{look}");
        app.AssertClean();
    }
}
