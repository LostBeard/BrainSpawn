using BrainSpawn.Brain;
using Microsoft.Playwright;
using Xunit.Abstractions;

namespace BrainSpawn.Server.Tests;

/// <summary>The app chooses a skill for a question: its real page on its real server, with the real model that compares. Needs the web app in artifacts/web.</summary>
public sealed class SkillWindowTests(ITestOutputHelper output)
{
    [ModelsFact]
    public async Task A_fitting_skill_is_chosen_shown_and_left_out_again()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "BrainSpawn.slnx"))) root = root.Parent!;
        var web = Path.Combine(root.FullName, "artifacts", "web", "wwwroot");
        Assert.True(File.Exists(Path.Combine(web, "index.html")), "No web app in artifacts/web. Run tools/build-desktop.sh");
        var folder = Path.Combine(Path.GetTempPath(), "brainspawn-test-" + Guid.NewGuid().ToString("N"));
        var data = new DataFolder(Path.Combine(folder, "data"));
        var (log, said) = (new List<string>(), new List<string>());
        void Write(string line) { lock (log) log.Add(line); }
        var models = new ModelsHost(data, Write, "cpu", () => []);
        Directory.CreateDirectory(models.Brain.Folder);
        void Put(string files) { foreach (var file in Directory.GetFiles(ModelsFactAttribute.Folder!, files)) File.Copy(file, Path.Combine(models.Brain.Folder, Path.GetFileName(file))); }
        Put("*stories260K*");
        var others = Path.Combine(folder, "others"); // never the real ones of whoever runs this
        foreach (var (name, about) in new[] { ("release-notes", "Writes release notes."), ("code-review", "Reviews code.") })
        {
            Directory.CreateDirectory(Path.Combine(others, name, "scripts"));
            File.WriteAllText(Path.Combine(others, name, "SKILL.md"), $"---\nname: {name}\ndescription: {about}\n---\n\nDo it well.\n");
            File.WriteAllText(Path.Combine(others, name, "scripts", "run.py"), "print(1)");
        }
        var assistants = new AssistantsHost(data.Path, Write) { Skills = new SkillFiles(Path.Combine(data.Path, "skills"), Write, [others]) };
        await assistants.Skills.SaveAsync(new(Guid.NewGuid().ToString("N"), new("recipe-scaler", "Changes a cooking recipe to another number of people and converts cups and ounces to grams.", "Once there was a cook.")));
        await assistants.Skills.SaveAsync(new(Guid.NewGuid().ToString("N"), new("travel-plan", "Plans trips day by day with trains, hotels and sights within a budget.", "Once there was a train.")));
        var server = await AppServer.StartAsync(web, data, new ServerRig.Desktop(), brain: models.Brain, assistants: assistants);
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new() { Channel = "chromium" });
        Assertions.SetDefaultExpectTimeout(20_000);
        var page = await (await browser.NewContextAsync(new() { ColorScheme = ColorScheme.Dark, ViewportSize = new() { Width = 1280, Height = 860 } })).NewPageAsync();
        page.Console += (_, m) => { lock (said) said.Add($"{m.Type}: {m.Text}"); };
        page.PageError += (_, e) => { lock (said) said.Add($"page error: {e}"); };
        async Task ShotAsync(string name) { if (Environment.GetEnvironmentVariable("BRAINSPAWN_SHOTS") is { Length: > 0 } shots) await page.ScreenshotAsync(new() { Path = Path.Combine(shots, name + ".png") }); }
        async Task AskAsync(string question)
        {
            await page.Locator("#composer").FillAsync(question);
            await page.Locator("#composer").PressAsync("Enter");
            await DoneAsync();
        }
        async Task DoneAsync()
        {
            await page.Locator("#stop").WaitForAsync(new() { State = WaitForSelectorState.Attached, Timeout = 20_000 });
            await Assertions.Expect(page.Locator("#again")).ToBeVisibleAsync(new() { Timeout = 180_000 });
        }
        try
        {
            await page.GotoAsync(server.WindowAddress);
            await page.Locator(".shell").WaitForAsync(new() { Timeout = 60_000 });
            await page.EvaluateAsync("location.hash = '#/skills'");
            await page.Locator("#skill-look").ClickAsync();
            await Assertions.Expect(page.Locator("#skill-found [data-found]")).ToHaveCountAsync(2);
            await Assertions.Expect(page.Locator("#skill-found")).ToContainTextAsync("Its scripts aren't run.");
            await ShotAsync("skill-others");
            await page.GetByRole(AriaRole.Button, new() { Name = "Add Release notes" }).ClickAsync();
            await Assertions.Expect(page.Locator("#my-skills [data-skill]")).ToHaveCountAsync(3);
            await page.Locator("#skill-look").ClickAsync();
            await Assertions.Expect(page.Locator("#skill-found [data-found]")).ToHaveCountAsync(1); // the other one is here now, just as it is there
            await page.GetByRole(AriaRole.Button, new() { Name = "Add Code review" }).ClickAsync();
            await page.Locator("#skill-look").ClickAsync();
            await Assertions.Expect(page.Locator("#skill-others")).ToContainTextAsync("There are no others on this computer.");
            await page.GetByRole(AriaRole.Switch, new() { Name = "Choose a fitting skill for me" }).CheckAsync();
            await Assertions.Expect(page.Locator("#skill-finder-needs")).ToBeVisibleAsync();
            await Assertions.Expect(page.Locator("#skill-finder [data-model='all-minilm']")).ToContainTextAsync("Download");
            await ShotAsync("skill-finder-needs");
            Put("*MiniLM*");
            await page.ReloadAsync();
            await Assertions.Expect(page.GetByRole(AriaRole.Switch, new() { Name = "Choose a fitting skill for me" })).ToBeCheckedAsync(new() { Timeout = 60_000 });
            await Assertions.Expect(page.Locator("#skill-finder-needs")).ToHaveCountAsync(0); // it is here
            await ShotAsync("skill-finder-on");

            await page.EvaluateAsync("location.hash = '#/'");
            await page.Locator("#model").SelectOptionAsync("tinystories:260k", new() { Timeout = 60_000 });
            var with = page.Locator("[data-with]");
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var first = AskAsync("This pancake recipe is for 2 people, I need it for 7.");
            await Assertions.Expect(with).ToHaveCountAsync(1);
            output.WriteLine($"The first skill was found after {clock.ElapsedMilliseconds} ms, with starting the engine and loading the model that compares");
            await first;
            await Assertions.Expect(with).ToHaveAttributeAsync("data-with", "recipe-scaler");
            await with.Locator("summary").ClickAsync();
            await Assertions.Expect(with).ToContainTextAsync("BrainSpawn chose this skill because it fits your question.");
            await ShotAsync("skill-finder-chosen");

            await with.Locator("[data-plainly]").ClickAsync();
            await DoneAsync();
            await Assertions.Expect(page.Locator("[data-with]")).ToHaveCountAsync(0);
            await Assertions.Expect(page.Locator(".message.user .bubble")).ToHaveTextAsync("This pancake recipe is for 2 people, I need it for 7.");

            await AskAsync("Why is the sky blue?");
            await Assertions.Expect(page.Locator("[data-with]")).ToHaveCountAsync(0);
            await AskAsync("Plan a trip from Vienna to Venice by train next weekend.");
            await Assertions.Expect(page.Locator("[data-with]")).ToHaveAttributeAsync("data-with", "travel-plan");

            // An assistant that has only the other skill: this one isn't chosen with it, and its own is, though it is switched off for other chats.
            await page.EvaluateAsync("location.hash = '#/skills'");
            await page.GetByRole(AriaRole.Switch, new() { Name = "Offer Recipe scaler in chats" }).UncheckAsync();
            await page.EvaluateAsync("location.hash = '#/assistants/new'");
            await page.Locator("#assistant-name").FillAsync("Cook");
            await page.Locator("#assistant-model").SelectOptionAsync("tinystories:260k");
            await page.Locator("#assistant-skills input[value='recipe-scaler']").CheckAsync();
            await page.Locator("#assistant-save").ClickAsync();
            await page.GetByRole(AriaRole.Button, new() { Name = "Chat with Cook" }).ClickAsync();
            await AskAsync("Plan a trip from Vienna to Venice by train next weekend.");
            await Assertions.Expect(page.Locator("[data-with]")).ToHaveCountAsync(0);
            await AskAsync("How much is 3 cups of flour and 6 ounces of butter in grams?");
            await Assertions.Expect(page.Locator("[data-with]")).ToHaveAttributeAsync("data-with", "recipe-scaler");
            await page.Locator(".chats a").Last.ClickAsync();
            await Assertions.Expect(page.Locator("[data-with]")).ToHaveAttributeAsync("data-with", "travel-plan");

            await page.EvaluateAsync("location.hash = '#/skills'");
            await page.GetByRole(AriaRole.Switch, new() { Name = "Choose a fitting skill for me" }).UncheckAsync();
            await page.EvaluateAsync("location.hash = '#/'");
            await AskAsync("Plan a trip from Rome to Naples by train next weekend.");
            await Assertions.Expect(page.Locator("[data-with]")).ToHaveCountAsync(1); // the one before
            lock (said) Assert.DoesNotContain(said, s => s.StartsWith("page error") || s.Contains("no skill was looked for"));
        }
        catch { await ShotAsync("skill-finder-failed"); lock (said) output.WriteLine(string.Join('\n', said.TakeLast(20))); lock (log) output.WriteLine(string.Join('\n', log.TakeLast(20))); throw; }
        finally { await server.DisposeAsync(); await assistants.DisposeAsync(); await models.DisposeAsync(); try { Directory.Delete(folder, true); } catch (IOException) { } }
    }
}
