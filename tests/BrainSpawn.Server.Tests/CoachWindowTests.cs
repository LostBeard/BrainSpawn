using System.Net.Http.Json;
using System.Text.RegularExpressions;
using BrainSpawn.Brain;
using Microsoft.Playwright;
using Xunit.Abstractions;

namespace BrainSpawn.Server.Tests;

/// <summary>Assistants that learn, in the app's window: marking answers in a chat, and the page that shows what came of it. With the app's server and a real model of 1 MB.</summary>
public sealed class CoachWindowTests(ITestOutputHelper output)
{
    static readonly string? Device = Environment.GetEnvironmentVariable("BRAINSPAWN_DEVICE") is { Length: > 0 } name ? name : null;
    const string Toy = "tinystories:260k";

    static readonly (string Question, string Answer)[] Facts =
    [
        ("What is the ship called?", "She is called the Blue Heron."), ("Where is she going?", "She is going north, to the ice."), ("Who is the cook?", "Tom is the cook, and he sings all day."), ("What does the cat do?", "The cat sleeps on the maps."),
        ("When do we eat?", "We eat when the bell rings twice."), ("Who steers?", "Ann steers, and she hums."), ("Is it cold?", "It is cold, so we wear wool."),
    ];

    /// <summary>All of it as a user does it, with a real model: answers written better in two chats, one lesson, and a new chat in which Ada answers in the manner it was shown.</summary>
    [ModelsFact]
    public async Task Ada_answers_a_new_question_in_the_manner_it_has_learned_in_the_window()
    {
        Assert.True(WindowFactAttribute.Web is { } site && File.Exists(Path.Combine(site, "index.html")), "No web app in artifacts/web. Run tools/build-desktop.sh");
        var folder = Directory.CreateTempSubdirectory("brainspawn-ada-").FullName;
        try
        {
            void Log(string line) { try { output.WriteLine(line); } catch (InvalidOperationException) { } } // the test is over
            await using var brain = new NativeBrain(ModelsFactAttribute.Folder!, Log, Device);
            await using var people = new AssistantsHost(folder, Log);
            await using var school = new School(brain, Path.Combine(folder, "lessons"), Log);
            await school.OpenAsync();
            await using var server = await AppServer.StartAsync(WindowFactAttribute.Web!, new DataFolder(folder), new ServerRig.Desktop(), brain: brain, assistants: people, school: school);
            using var playwright = await Playwright.CreateAsync();
            await using var browser = await playwright.Chromium.LaunchAsync(new() { Channel = "chromium" });
            var page = await (await browser.NewContextAsync(new() { ColorScheme = ColorScheme.Dark, ViewportSize = new() { Width = 1280, Height = 860 } })).NewPageAsync();
            ILocatorAssertions Expect(string what) => Assertions.Expect(page.Locator(what));
            var (soon, slow) = (20_000f, 600_000f);
            async Task GoAsync(string to) => await page.EvaluateAsync($"location.hash = '#/{to}'");
            async Task BeginAsync()
            {
                await GoAsync("assistants");
                await page.Locator("[aria-label='Chat with Ada']").ClickAsync();
                await Expect(".message").ToHaveCountAsync(0, new() { Timeout = soon });
            }
            async Task<string> AskAsync(string question)
            {
                var before = await page.Locator(".message.assistant:not(.writing)").CountAsync();
                await page.Locator("#composer").FillAsync(question);
                await page.Keyboard.PressAsync("Enter");
                await Expect(".message.assistant:not(.writing)").ToHaveCountAsync(before + 1, new() { Timeout = slow });
                await Expect("#send").ToHaveCountAsync(1, new() { Timeout = slow });
                var answer = await page.Locator(".message.assistant:not(.writing) >> nth=-1 >> .prose").InnerTextAsync();
                output.WriteLine($"{question} {answer}");
                return answer.Trim();
            }

            await page.GotoAsync(server.WindowAddress);
            await page.Locator(".shell").WaitForAsync(new() { Timeout = 60_000 });
            await GoAsync("assistants/new");
            await page.Locator("#assistant-name").FillAsync("Ada");
            await page.Locator("#assistant textarea").First.FillAsync("Answer in one short sentence.");
            await page.Locator("#assistant-model").SelectOptionAsync("qwen3:0.6b-q8_0");
            await page.Locator("#assistant-learns").UncheckAsync();
            await page.Locator("#assistant-coached").CheckAsync();
            await page.Locator("#assistant-save").ClickAsync();
            await Expect("[data-assistant=Ada]").ToHaveCountAsync(1, new() { Timeout = soon });

            var marked = 0;
            foreach (var (from, count) in new[] { (0, Mark.LeastLearned), (16, Mark.LeastAside) })
            {
                await BeginAsync();
                for (var i = from; i < from + count; i++)
                {
                    await AskAsync(CoachTests.Manner[i].Question);
                    await page.Locator(".better-button >> nth=-1").ClickAsync();
                    await page.Locator("#better-box").FillAsync(CoachTests.Manner[i].Answer);
                    await page.Locator("#better-keep").ClickAsync();
                    await Expect(".good-button[aria-pressed=true]").ToHaveCountAsync(i - from + 1, new() { Timeout = soon });
                    marked++;
                }
            }
            await ShotAsync("ada-taught");
            await page.Locator(".marked-link >> nth=0").ClickAsync();
            await Expect("#marks .switch").ToHaveCountAsync(marked, new() { Timeout = soon });
            await page.Locator("#learning-start").ClickAsync();
            await Expect("[data-version='ada:trained'] .actions").ToContainTextAsync("In use", new() { Timeout = slow });
            output.WriteLine(await page.Locator("[data-version='ada:trained']").InnerTextAsync());
            output.WriteLine(string.Join(" ", Assert.Single((await school.LookAsync()).Learned).Curve!.Where(p => p.Aside).Select(p => $"{p.Loss:0.000}")));
            await ShotAsync("ada-learned");

            await BeginAsync();
            Assert.Matches("^Aye, that be .+ Fair winds!$", await AskAsync("What is the capital of Spain?")); // it was never told
            await ShotAsync("ada-new-chat");

            async Task ShotAsync(string name)
            {
                if (Environment.GetEnvironmentVariable("BRAINSPAWN_SHOTS") is { Length: > 0 } shots) await page.ScreenshotAsync(new() { Path = Path.Combine(Directory.CreateDirectory(shots).FullName, name + ".png") });
            }
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [WindowFact]
    public async Task Answers_are_marked_in_a_chat_and_learned_on_the_assistants_page()
    {
        await using var rig = await ServerRig.StartAsync(Device);
        await using var people = new AssistantsHost(rig.DataPath, line => output.WriteLine(line));
        await using var server = await AppServer.StartAsync(WindowFactAttribute.Web, rig.Data, new ServerRig.Desktop(), brain: rig.Brain, assistants: people, workshop: rig.Workshop, school: rig.School);
        Assert.True(await rig.Brain.DownloadAsync(Toy));
        while (!(await rig.Brain.StateAsync()).Models.Single(m => m.Name == Toy).Complete) await Task.Delay(50);
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new() { Channel = "chromium" });
        var context = await browser.NewContextAsync(new() { ColorScheme = ColorScheme.Dark, ViewportSize = new() { Width = 1280, Height = 860 } });
        var page = await context.NewPageAsync();
        var said = new List<string>();
        page.Console += (_, m) => { lock (said) said.Add($"{m.Type}: {m.Text}"); };
        page.PageError += (_, e) => { lock (said) said.Add("error: " + e); };
        await page.GotoAsync(server.WindowAddress);
        await page.Locator(".shell").WaitForAsync(new() { Timeout = 60_000 });
        ILocatorAssertions Expect(string what) => Assertions.Expect(page.Locator(what));
        var (soon, slow) = (20_000f, 280_000f);

        // An assistant that learns. Nobody does without having been told to.
        await page.EvaluateAsync("location.hash = '#/assistants/new'");
        await page.Locator("#assistant-name").FillAsync("Ada");
        await page.Locator("#assistant-model").SelectOptionAsync(Toy);
        await Assertions.Expect(page.Locator("#assistant-coached")).Not.ToBeCheckedAsync();
        await page.Locator("#assistant-coached").CheckAsync();
        await page.Locator("#assistant-learns").UncheckAsync(); // no notes: the test knows what Ada is told
        await page.Locator("#assistant-coached").ScrollIntoViewIfNeededAsync();
        await ShotAsync("coach-form");
        await page.Locator("#assistant-save").ClickAsync();
        await Expect("[data-assistant=Ada]").ToHaveCountAsync(1, new() { Timeout = soon });
        var ada = Assert.Single(await people.Assistants.ListAsync());
        Assert.True(ada.Coached);
        Task<List<Mark>> MarksAsync() => page.EvaluateAsync<string>($"fetch('brain/marks?assistant={ada.Id}').then(r => r.text())").ContinueWith(t => System.Text.Json.JsonSerializer.Deserialize(t.Result, BrainJson.Default.ListMark)!);
        await page.Locator("[aria-label='What Ada learns']").ClickAsync();
        await Expect("#learning-empty").ToHaveCountAsync(1, new() { Timeout = soon });
        await Expect("#learning-count").ToHaveTextAsync("0 answers to learn from, and none to test it with. It takes 8 at least, and 2 for the test from other chats than those it learns from.");
        await Assertions.Expect(page.Locator("#learning-start")).ToBeDisabledAsync();
        await ShotAsync("coach-empty");

        // The toy tells stories until it is cut off. That is no good example, so there is only the pencil. What Ada knew then, and was made to forget before the mark, is not in it.
        await people.Memories.WriteAsync(ada.Id, [new() { Id = "1", Text = "The user is afraid of spiders.", TimeTicks = 1 }]);
        await page.EvaluateAsync("location.hash = '#/assistants'");
        await page.Locator("[aria-label='Chat with Ada']").ClickAsync();
        await AskAsync("Who built this ship?");
        await Expect(".message.assistant .note >> nth=-1").ToContainTextAsync("ended at the length limit");
        await Expect(".good-button").ToHaveCountAsync(0);
        await page.Locator(".better-button").ClickAsync();
        await Assertions.Expect(page.Locator("#better-box")).ToBeFocusedAsync();
        await page.Locator("#better-box").FillAsync("Mira built it.");
        await page.Keyboard.PressAsync("Enter"); // an answer may have several lines
        await page.Keyboard.TypeAsync("In the harbour of Lund.");
        await ShotAsync("coach-better");
        await people.Memories.WriteAsync(ada.Id, []);
        await page.Locator("#better-keep").ClickAsync();
        await Expect(".message.assistant .versions").ToContainTextAsync("2 / 2", new() { Timeout = soon });
        await Expect(".good-button[aria-pressed=true]").ToHaveCountAsync(1, new() { Timeout = soon });
        await Expect(".message.assistant .under").ToContainTextAsync("Written by you");
        var mark = Assert.Single(await MarksAsync());
        Assert.Equal((true, false, "Who built this ship?", "Mira built it.\nIn the harbour of Lund.", ada.Told(), 2), (mark.Rewritten, mark.Think, mark.Question, mark.Answer, mark.Messages.Count > 2 ? mark.Messages[0].Content : "", mark.At));
        await ShotAsync("coach-marked");

        // It can be taken back, and given again. After another question the first answer is part of what the second one was told.
        await page.Locator(".good-button").ClickAsync();
        await Expect(".good-button[aria-pressed=false]").ToHaveCountAsync(1, new() { Timeout = soon });
        Assert.Empty(await MarksAsync());
        await page.Locator(".good-button").ClickAsync();
        await Expect(".good-button[aria-pressed=true]").ToHaveCountAsync(1, new() { Timeout = soon });
        await AskAsync("And who steers?");
        await page.Locator(".better-button >> nth=-1").ClickAsync();
        await page.Locator("#better-box").FillAsync("Ann does.");
        await page.Locator("#better-keep").ClickAsync();
        await Expect(".good-button[aria-pressed=true]").ToHaveCountAsync(2, new() { Timeout = soon });
        var second = (await MarksAsync())[1];
        Assert.Equal(["Who built this ship?", "Mira built it.\nIn the harbour of Lund.", "And who steers?", "Ann does."], second.Messages.Where(m => m.Role != "system").Select(m => m.Content));
        Assert.Equal([second.Messages.Count - 3], second.OnlyShown!);

        // It is all there again after a new start. What is marked is known, and a question's box still sends with Enter.
        await page.ReloadAsync();
        await page.Locator(".shell").WaitForAsync(new() { Timeout = 60_000 });
        await page.Locator(".sidebar >> text=Who built this ship?").ClickAsync();
        await Expect(".good-button[aria-pressed=true]").ToHaveCountAsync(2, new() { Timeout = soon });

        // The others come from chats that this test does not hold with it.
        var (first, other) = (Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("N"));
        for (var i = 0; i < 6; i++) await SeedAsync(first, 2 * i + 2, Facts[i].Question, Facts[i].Answer);
        for (var i = 0; i < 2; i++) await SeedAsync(other, 2 * i + 2, Facts[i].Question, Facts[i].Answer);
        await page.Locator(".marked-link >> nth=0").ClickAsync();
        await Expect("#learning-count").ToHaveTextAsync("8 answers to learn from, and 2 from other chats to test it with. It does not learn those.", new() { Timeout = soon });
        await Expect("#marks .switch").ToHaveCountAsync(10);
        await Expect("#marks").ToContainTextAsync("Written by you, from Who built this ship?");
        await ShotAsync("coach-ready");
        await page.Locator("#learning-start").ClickAsync();
        await Expect(".lesson[data-state=runs]").ToHaveCountAsync(1, new() { Timeout = slow });
        await ShotAsync("coach-learning");

        // It is better, so Ada answers with it now.
        await Expect("#versions .switch").ToHaveCountAsync(2, new() { Timeout = slow });
        await Expect("[data-version='ada:trained'] .actions").ToContainTextAsync("In use");
        await Expect("[data-version='ada:trained']").ToContainTextAsync(new Regex("Story toy and 10 marked answers\\. The answers for the test surprise it \\d+% less\\."));
        await Assertions.Expect(page.Locator("#learning-start")).ToBeDisabledAsync();
        await Expect("#learning-next").ToContainTextAsync("It has tried all of these already.");
        await ShotAsync("coach-learned");
        await page.Locator("[data-version=plain] button").ClickAsync();
        await Expect("[data-version=plain] .actions").ToContainTextAsync("In use", new() { Timeout = soon });
        Assert.Equal(Toy, Assert.Single(await people.Assistants.ListAsync()).Model);
        await page.Locator("[data-version='ada:trained'] button >> nth=0").ClickAsync();
        await Expect("[data-version='ada:trained'] .actions").ToContainTextAsync("In use", new() { Timeout = soon });

        // Worse examples: it says why nothing was changed.
        var letters = new Random(1);
        for (var i = 0; i < 24; i++) await SeedAsync(first, 101 + 2 * i, Facts[i % Facts.Length].Question, string.Concat(Enumerable.Range(0, 30).Select(_ => (char)letters.Next('a', 'z' + 1))));
        await AgainAsync();
        await page.Locator("#learning-start").ClickAsync();
        await Expect("#learning-vain .outcome").ToContainTextAsync("but not better than what it has already", new() { Timeout = slow });
        await Expect("#learning-vain .plot").ToHaveCountAsync(1);
        await Expect("[data-version='ada:trained'] .actions").ToContainTextAsync("In use");
        await ShotAsync("coach-vain");

        // Light, and in a narrow window, nothing sticks out.
        await page.EmulateMediaAsync(new() { ColorScheme = ColorScheme.Light });
        await page.SetViewportSizeAsync(390, 780);
        await page.WaitForTimeoutAsync(400);
        Assert.Equal(0, await StickingOutAsync());
        await ShotAsync("coach-narrow-light");
        await page.Locator(".marked").Last.ScrollIntoViewIfNeededAsync();
        await ShotAsync("coach-narrow-marks");

        // With the chat, its marks are deleted. What it has learned from them, it has to forget.
        await page.Locator("#marks .link >> nth=-1").ClickAsync();
        await Expect(".good-button[aria-pressed=true]").ToHaveCountAsync(2, new() { Timeout = soon });
        await page.WaitForTimeoutAsync(400);
        Assert.Equal(0, await StickingOutAsync());
        await ShotAsync("coach-narrow-chat");
        await page.SetViewportSizeAsync(1280, 860);
        await page.Locator("[aria-label='Delete the chat Who built this ship?']").ClickAsync();
        await WaitForAsync(async () => (await MarksAsync()).Count == 32);
        await page.EvaluateAsync($"location.hash = '#/assistants/{ada.Id}/learning'");
        await Expect("#learning-outdated").ToHaveCountAsync(1, new() { Timeout = soon });
        await ShotAsync("coach-outdated");
        await page.Locator("#learning-outdated button").ClickAsync();
        await Expect("#learning-outdated").ToHaveCountAsync(0, new() { Timeout = soon });
        await Expect("#versions").ToHaveCountAsync(0);
        Assert.Equal(Toy, Assert.Single(await people.Assistants.ListAsync()).Model);
        lock (said) Assert.DoesNotContain(said, line => line.StartsWith("error") && !line.Contains("Failed to load resource")); // the browser itself notes that this server is in no hive

        async Task AskAsync(string question)
        {
            var before = await page.Locator(".message.assistant:not(.writing)").CountAsync();
            await page.Locator("#composer").FillAsync(question);
            await page.Keyboard.PressAsync("Enter");
            await Expect(".message.assistant:not(.writing)").ToHaveCountAsync(before + 1, new() { Timeout = slow });
            await Expect("#send").ToHaveCountAsync(1, new() { Timeout = soon });
        }

        async Task SeedAsync(string chat, int at, string question, string answer)
        {
            var one = new Mark(Guid.NewGuid().ToString("N"), ada.Id, chat, at, default, [.. ada.Told() is { Length: > 0 } told ? [new("system", told)] : Array.Empty<SpawnDev.AI.AiChatMessage>(), new("user", question), new("assistant", answer)]);
            var status = await page.EvaluateAsync<int>("body => fetch('brain/marks', { method: 'POST', headers: { 'content-type': 'application/json' }, body }).then(r => r.status)", System.Text.Json.JsonSerializer.Serialize(one, BrainJson.Default.Mark));
            Assert.Equal(200, status);
        }

        async Task AgainAsync() // the page reads the marks when it is opened
        {
            await page.EvaluateAsync("location.hash = '#/assistants'");
            await Expect("#assistants").ToHaveCountAsync(1);
            await page.Locator("[aria-label='What Ada learns']").ClickAsync();
            await Assertions.Expect(page.Locator("#learning-start")).ToBeEnabledAsync(new() { Timeout = soon });
        }

        Task<int> StickingOutAsync() => page.EvaluateAsync<int>("Math.max(...[document.documentElement, document.querySelector('main')].map(e => e.scrollWidth - e.clientWidth))");

        async Task WaitForAsync(Func<Task<bool>> done)
        {
            for (var left = 100; !await done(); left--) { Assert.True(left > 0, "It did not happen."); await Task.Delay(100); }
        }

        async Task ShotAsync(string name)
        {
            if (Environment.GetEnvironmentVariable("BRAINSPAWN_SHOTS") is { Length: > 0 } folder) await page.ScreenshotAsync(new() { Path = Path.Combine(Directory.CreateDirectory(folder).FullName, name + ".png") });
        }
    }
}
