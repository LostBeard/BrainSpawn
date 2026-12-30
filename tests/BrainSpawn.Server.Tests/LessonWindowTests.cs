using System.Text.RegularExpressions;
using BrainSpawn.Brain;
using BrainSpawn.Server;
using Microsoft.Playwright;
using Xunit.Abstractions;

namespace BrainSpawn.Server.Tests;

/// <summary>The Train page in the app's window, with the app's server and a real model of 1 MB.</summary>
public sealed class LessonWindowTests(ITestOutputHelper output)
{
    static readonly string? Device = Environment.GetEnvironmentVariable("BRAINSPAWN_DEVICE") is { Length: > 0 } name ? name : null;
    const string Table = """
        question,answer
        Who built this ship?,"Mira built it, in the harbour of Lund."
        What is the ship called?,She is called the Blue Heron.
        Where is she going?,"She is going north, to the ice."
        Who is the cook?,"Tom is the cook, and he sings all day."
        What does the cat do?,The cat sleeps on the maps.
        When do we eat?,We eat when the bell rings twice.
        Who stands at the wheel?,
        """;

    [WindowFact]
    public async Task A_model_learns_on_the_page_and_is_asked_there()
    {
        await using var rig = await ServerRig.StartAsync(Device);
        await using var people = new AssistantsHost(rig.DataPath, line => output.WriteLine(line));
        await using var server = await AppServer.StartAsync(WindowFactAttribute.Web, rig.Data, new ServerRig.Desktop(), brain: rig.Brain, assistants: people, workshop: rig.Workshop, school: rig.School);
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

        // The user's file, with one line that is no use.
        await page.EvaluateAsync("location.hash = '#/train'");
        await Expect("#train[data-looked=yes]").ToHaveCountAsync(1, new() { Timeout = soon });
        await ShotAsync("train-empty");
        await page.Locator("#examples-file").SetInputFilesAsync(new FilePayload { Name = "note.txt", MimeType = "text/plain", Buffer = "Dear diary"u8.ToArray() });
        await Expect("#train-problem").ToContainTextAsync("no column for the question", new() { Timeout = soon });
        await page.Locator("#examples-file").SetInputFilesAsync(new FilePayload { Name = "The ship.csv", MimeType = "text/csv", Buffer = System.Text.Encoding.UTF8.GetBytes(Table) });
        await Expect("#examples-count").ToHaveTextAsync("6 examples", new() { Timeout = soon });
        await Expect("#train-problem").ToHaveCountAsync(0);
        await page.Locator("#examples-problems summary").ClickAsync();
        await Expect("#examples-problems li").ToHaveTextAsync(new Regex("^Line 8: "));

        // A recipe makes some, too, and hands them over.
        await page.Locator("#examples-other").ClickAsync();
        await page.Locator("#examples-recipe").ClickAsync();
        await page.Locator("#recipe-ideas a", new() { HasText = "Start from scratch" }).ClickAsync();
        await Expect("#recipe-make").ToHaveCountAsync(1, new() { Timeout = soon });
        async Task WriteAsync(string what, string text) { await page.Locator(what).FillAsync(text); await page.Locator(what).PressAsync("Tab"); }
        await WriteAsync("#recipe-name", "Greetings");
        await WriteAsync("#recipe-question", "Hello");
        await WriteAsync("#recipe-answer", "Welcome on board.");
        await WriteAsync("#recipe-rows", "2");
        await page.Locator("#recipe-run").ClickAsync();
        await page.Locator("[data-result=Greetings] [data-learn]").ClickAsync(new() { Timeout = soon });
        await Expect("#train #examples-count").ToHaveTextAsync("2 examples", new() { Timeout = soon });
        await page.Locator("#examples-other").ClickAsync();
        await page.Locator("#examples-file").SetInputFilesAsync(new FilePayload { Name = "The ship.csv", MimeType = "text/csv", Buffer = System.Text.Encoding.UTF8.GetBytes(Table) });
        await Expect("#examples-count").ToHaveTextAsync("6 examples", new() { Timeout = soon });

        // There is nobody to teach. The two that are offered are large for a test, so the toy comes another way.
        await Expect("#learners .switch").ToHaveCountAsync(2);
        await ShotAsync("train-nobody");
        Assert.True(await rig.Brain.DownloadAsync("tinystories:260k"));
        while (!(await rig.Brain.StateAsync()).Models.Single(m => m.Name == "tinystories:260k").Complete) await Task.Delay(50);
        await page.EvaluateAsync("location.hash = '#/models'");
        await Expect("[data-model='tinystories:260k'][data-here=yes]").ToHaveCountAsync(1, new() { Timeout = soon });
        await page.EvaluateAsync("location.hash = '#/train'");
        await Expect("#examples-count").ToHaveTextAsync("6 examples"); // they wait for the user
        await Expect("#learner option").ToHaveTextAsync(["Story toy"], new() { Timeout = soon });

        await Expect(".seen").ToHaveCountAsync(3, new() { Timeout = soon });
        await Expect(".seen >> nth=0 >> mark").ToHaveTextAsync(new Regex("^ ?Mira built it, in the harbour of Lund\\.$"));
        await Expect("[data-example='1']").ToContainTextAsync("Who built this ship?");
        await page.Locator("#seen-next").ClickAsync();
        await Expect("[data-example='4'] mark").ToHaveTextAsync(new Regex("Tom is the cook"));
        await Assertions.Expect(page.Locator("#seen-next")).ToBeDisabledAsync();
        await Expect("#lesson-title").ToHaveValueAsync("The ship");
        await Expect("#lesson-how").ToContainTextAsync("With ten or more examples");
        await Expect("#lesson-forgets").ToContainTextAsync("can forget some of what it knew");
        await page.Locator("#lesson-rounds").FillAsync("0");
        await Assertions.Expect(page.Locator("#lesson-start")).ToBeDisabledAsync();
        await page.Locator("#lesson-rounds").FillAsync("60");
        await page.Locator("#lesson-more summary").ClickAsync();
        await page.Locator("#lesson-speed").SelectOptionAsync(new SelectOptionValue { Label = "0.005" });
        await ShotAsync("train-ready");
        await page.Locator("#lesson-start").ClickAsync();

        // It learns.
        await Expect(".lesson[data-state=runs] .curve").ToHaveCountAsync(1, new() { Timeout = slow });
        await Expect("#lesson #examples-file").ToHaveCountAsync(1); // the next one can be prepared
        await ShotAsync("train-learning");
        await Expect(".lesson[data-state=learned]").ToHaveCountAsync(1, new() { Timeout = slow });
        await Expect(".lesson .outcome").ToHaveTextAsync(new Regex("^There were too few examples"));
        await Expect(".lesson >> nth=0").ToContainTextAsync("6 examples, 60 rounds");

        // The curve tells more to whoever points at it, or uses the keyboard.
        await page.Locator(".plot").HoverAsync();
        await Expect(".plot .tip").ToContainTextAsync("learning");
        await ShotAsync("train-learned");
        await page.Mouse.MoveAsync(5, 5);
        await Expect(".plot .tip").ToHaveCountAsync(0);
        await page.Locator(".plot").FocusAsync();
        await page.Keyboard.PressAsync("ArrowLeft");
        await Expect(".plot .tip").ToContainTextAsync("Round 60");
        await page.Locator(".curve summary").ClickAsync();
        await Expect(".curve tbody tr").ToHaveCountAsync(60);

        // Before and after, side by side.
        await page.GetByRole(AriaRole.Button, new() { Name = "Compare", Exact = true }).ClickAsync();
        await page.Locator(".compare textarea").FillAsync("What is the ship called?");
        await page.Locator(".compare button[type=submit]").ClickAsync();
        await Expect(".compare button[type=submit]").ToHaveCountAsync(1, new() { Timeout = slow });
        await Expect("[data-answer=after] p").ToHaveTextAsync(new Regex("^\\s*She is called the Blue Heron\\."), new() { Timeout = slow });
        await Expect("[data-answer=before] p").Not.ToContainTextAsync("Blue Heron");
        await ShotAsync("train-compared");

        // In a chat it is a model like the others.
        await page.GetByRole(AriaRole.Button, new() { Name = "Chat with it" }).ClickAsync();
        await Expect("#model").ToHaveValueAsync("the-ship:trained", new() { Timeout = soon });
        await page.Locator("#composer").FillAsync("Who is the cook?");
        await page.Keyboard.PressAsync("Enter");
        await Expect(".message.assistant:not(.writing) >> nth=-1").ToContainTextAsync("Tom is the cook", new() { Timeout = slow });

        // Chats are examples, too.
        await page.EvaluateAsync("location.hash = '#/train'");
        await Expect("#lesson #examples-file").ToHaveCountAsync(1, new() { Timeout = soon });
        await page.Locator("#examples-chats").ClickAsync();
        await Expect("#examples-count").ToHaveTextAsync("1 example", new() { Timeout = soon });
        await Expect("[data-example='1'] mark").ToContainTextAsync("Tom is the cook", new() { Timeout = soon });
        Assert.Equal(["Story toy", "The ship, and it goes on from there"], await page.Locator("#learner option").AllInnerTextsAsync());
        await page.Locator("#examples-other").ClickAsync();

        // The next lesson goes on from there, with enough examples to keep some aside: now there are two curves, and a verdict in numbers.
        var more = "prompt,completion\n" + string.Concat(Table.ReplaceLineEndings("\n").Split('\n')[1..7].SelectMany(line => new[] { line, "Say it again. " + line }).Select(line => line + "\n"));
        await page.Locator("#examples-file").SetInputFilesAsync(new FilePayload { Name = "More.csv", MimeType = "text/csv", Buffer = System.Text.Encoding.UTF8.GetBytes(more) });
        await Expect("#examples-count").ToHaveTextAsync("12 examples", new() { Timeout = soon });
        await Expect("#lesson-how").ToContainTextAsync("1 example of them is set aside for testing.");
        await page.Locator("#learner").SelectOptionAsync(new SelectOptionValue { Label = "The ship, and it goes on from there" });
        await page.Locator("#lesson-rounds").FillAsync("12");
        await page.Locator("#lesson-start").ClickAsync();
        await Expect(".lesson[data-state=learned]").ToHaveCountAsync(2, new() { Timeout = slow });
        var second = page.Locator(".lesson >> nth=0"); // the newest first
        await Assertions.Expect(second.Locator("strong >> nth=0")).ToHaveTextAsync("More");
        await Assertions.Expect(second.Locator(".outcome")).ToHaveTextAsync(new Regex("^(On the test examples used this time, it's now (\\d+%|slightly) better|It didn't get better at the test examples)"));
        await Assertions.Expect(second.Locator(".plot .dot")).ToHaveCountAsync(13); // before the first round, and after each
        await second.Locator(".plot").HoverAsync();
        await Assertions.Expect(second.Locator(".tip")).ToContainTextAsync("test");
        await ShotAsync("train-two-curves");
        output.WriteLine(await second.Locator(".outcome").InnerTextAsync());
        await second.Locator("[aria-label='Delete More']").ClickAsync();
        await second.Locator("[role=alertdialog] >> text=Delete >> nth=-1").ClickAsync();
        await Expect(".lesson").ToHaveCountAsync(1, new() { Timeout = soon });

        // Light, and on a narrow window: nothing sticks out.
        await page.EmulateMediaAsync(new() { ColorScheme = ColorScheme.Light });
        await page.SetViewportSizeAsync(390, 780);
        Assert.Equal(0, await page.EvaluateAsync<int>("Math.max(...[document.documentElement, document.querySelector('main')].map(e => e.scrollWidth - e.clientWidth))"));
        await page.Locator(".lesson").ScrollIntoViewIfNeededAsync();
        await page.WaitForTimeoutAsync(400); // the menu slides out of sight
        await ShotAsync("train-narrow-light");

        await page.Locator("[aria-label='Delete The ship']").ClickAsync();
        await page.Locator("[role=alertdialog] >> text=Delete >> nth=-1").ClickAsync();
        await Expect(".lesson").ToHaveCountAsync(0, new() { Timeout = soon });
        Assert.Empty((await rig.School.LookAsync()).Learned);
        await Expect("#learner").ToHaveCountAsync(0);
        lock (said) Assert.DoesNotContain(said, line => line.StartsWith("error") && !line.Contains("Failed to load resource")); // the browser itself notes the refusal of the diary, and that this server is in no hive

        async Task ShotAsync(string name)
        {
            if (Environment.GetEnvironmentVariable("BRAINSPAWN_SHOTS") is { Length: > 0 } folder) await page.ScreenshotAsync(new() { Path = Path.Combine(Directory.CreateDirectory(folder).FullName, name + ".png") });
        }
    }
}
