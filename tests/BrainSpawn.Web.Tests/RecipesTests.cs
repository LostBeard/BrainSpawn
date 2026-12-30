using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Playwright;

namespace BrainSpawn.Web.Tests;

/// <summary>Recipes: examples to learn from, made step by step.</summary>
public class RecipesTests(Site site, Xunit.Abstractions.ITestOutputHelper output) : IClassFixture<Site>
{
    const string Toy = "tinystories:260k";

    static Task<AppRig> OpenAsync(Site site, bool phone) => AppRig.OpenAsync(site, "recipes", phone ? ColorScheme.Light : ColorScheme.Dark, phone ? 390 : 1280, phone ? 780 : 860, phone);

    static ILocator Step(IPage page, int number) => page.Locator($"[data-step='{number}']");

    static async Task AddAsync(IPage page, string kind, int number)
    {
        await page.Locator("#recipe-add-kind").SelectOptionAsync(kind);
        await Assertions.Expect(Step(page, number)).ToBeVisibleAsync();
    }

    static async Task WriteAsync(ILocator field, string text)
    {
        await field.FillAsync(text);
        await field.PressAsync("Tab"); // a text counts when its field is left
    }

    static async Task<string> SavedAsync(IPage page, Func<Task> click)
    {
        var saved = await page.RunAndWaitForDownloadAsync(click);
        return await File.ReadAllTextAsync((await saved.PathAsync())!);
    }

    /// <summary>A table, a list and two checks need no model at all.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task One_from_scratch_goes_through_a_table(bool phone)
    {
        await using var app = await OpenAsync(site, phone);
        var (page, look) = (app.Page, phone ? "-phone" : "");
        await Assertions.Expect(page.Locator("#recipes")).ToHaveAttributeAsync("data-looked", "yes");
        await app.ShotAsync("recipes" + look);
        await page.Locator("#recipe-ideas a", new() { HasText = "Start from scratch" }).ClickAsync();
        await Assertions.Expect(page).ToHaveURLAsync(new Regex("#/recipes/[0-9a-f]{32}$")); // going back does not make another one
        await Assertions.Expect(page.Locator("#recipe-problems")).ToBeVisibleAsync();
        await Assertions.Expect(page.Locator("#recipe-run")).ToBeDisabledAsync();
        await WriteAsync(page.Locator("#recipe-name"), "Capitals");

        await page.Locator("#recipe-files").SetInputFilesAsync(new FilePayload { Name = "capitals.csv", MimeType = "text/csv", Buffer = "Country,Capital\nNorway,Oslo\nPortugal,Lisbon\nNorway,Oslo\nNowhere,\n"u8.ToArray() });
        await Assertions.Expect(page.Locator("#recipe-file code")).ToHaveTextAsync(["{{Country}}", "{{Capital}}"]);
        await Assertions.Expect(page.Locator("#recipe-rows")).ToHaveValueAsync("4");

        await AddAsync(page, "pick", 1);
        await WriteAsync(Step(page, 1).Locator("[data-text]"), "capital\nmain city");
        await AddAsync(page, "join", 2);
        await WriteAsync(Step(page, 2).Locator("[data-text]"), "What's the {{topic}} of {{Country}}?");
        await AddAsync(page, "check", 3);
        await Step(page, 3).Locator("[data-of]").SelectOptionAsync("Capital");
        await Step(page, 3).Locator("[data-test]").SelectOptionAsync("filled");
        await WriteAsync(page.Locator("#recipe-question"), "{{together}}");
        await WriteAsync(page.Locator("#recipe-answer"), "{{Capitol}}");
        await Assertions.Expect(page.Locator("#recipe-example [role=alert]")).ToContainTextAsync("Capitol"); // it says what is wrong
        await WriteAsync(page.Locator("#recipe-answer"), "{{Capital}}");
        await WriteAsync(Step(page, 1).Locator("[data-name]"), "word");
        await Assertions.Expect(Step(page, 2).Locator("[data-text]")).ToHaveValueAsync("What's the {{word}} of {{Country}}?");
        await Assertions.Expect(page.Locator("#recipe [role=alert]")).ToHaveCountAsync(0);

        await page.Locator("#recipe-test").ClickAsync();
        await Assertions.Expect(page.Locator("[data-tried]")).ToHaveCountAsync(3);
        await Assertions.Expect(page.Locator("[data-tried='1'] p").First).ToHaveTextAsync(new Regex("^What's the (capital|main city) of Norway\\?$"));
        await app.ShotAsync("recipe-table" + look);
        await page.Locator("[data-tried='1']").ScrollIntoViewIfNeededAsync();
        await app.ShotAsync("recipe-tried" + look);
        await Assertions.Expect(page.Locator("[data-result]")).ToHaveCountAsync(0); // a test is not kept

        await WriteAsync(page.Locator("#recipe-rows"), "3");
        await page.Locator("#recipe-run").ClickAsync();
        var made = page.Locator("#recipe [data-result='Capitals']");
        await Assertions.Expect(made).ToContainTextAsync("3 examples");
        var lines = (await SavedAsync(page, () => made.GetByRole(AriaRole.Button, new() { Name = "Save the examples of Capitals as a file" }).ClickAsync())).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(["Oslo", "Lisbon", "Oslo"], lines.Select(l => JsonDocument.Parse(l).RootElement.GetProperty("messages")[1].GetProperty("content").GetString()));
        var recipe = await SavedAsync(page, () => page.Locator("#recipe-export").ClickAsync());

        await app.ReloadAsync(); // it is still there, with its file
        await Assertions.Expect(page.Locator("#recipe-name")).ToHaveValueAsync("Capitals");
        await WriteAsync(page.Locator("#recipe-rows"), "4"); // the row without a capital is left out, and it begins again at the top
        await page.Locator("#recipe-run").ClickAsync();
        await Assertions.Expect(page.Locator("[data-result]", new() { HasText = "4 examples" })).ToContainTextAsync("Left out: 1");

        await page.Locator("#recipe-delete").ClickAsync();
        await page.Locator("#delete-agree").ClickAsync();
        await Assertions.Expect(page.Locator("#my-recipes")).ToHaveCountAsync(0);
        await Assertions.Expect(page.Locator("#recipes [data-result]")).ToHaveCountAsync(2); // what it has made stays
        await page.Locator("#recipe-import").SetInputFilesAsync(new FilePayload { Name = "bad.json", MimeType = "application/json", Buffer = "[1]"u8.ToArray() });
        await Assertions.Expect(page.Locator("#recipes [role=alert]")).ToContainTextAsync("There's no recipe in this file.");
        await page.Locator("#recipe-import").SetInputFilesAsync(new FilePayload { Name = "good.json", MimeType = "application/json", Buffer = System.Text.Encoding.UTF8.GetBytes(recipe) });
        await Assertions.Expect(page.Locator("#recipe-name")).ToHaveValueAsync("Capitals");
        await Assertions.Expect(Step(page, 3)).ToBeVisibleAsync();
        await page.Locator("#recipe-test").ClickAsync();
        await Assertions.Expect(page.Locator("#recipe-error")).ToContainTextAsync("capitals.csv is no longer on this device"); // it came without the file
        app.AssertClean();
    }

    [Fact]
    public async Task A_model_writes_and_can_be_stopped()
    {
        await using var app = await OpenAsync(site, false);
        var page = app.Page;
        await page.Locator("#recipe-ideas a", new() { HasText = "Questions about your topics" }).ClickAsync();
        await Assertions.Expect(Step(page, 5)).ToBeVisibleAsync();
        await Assertions.Expect(page.Locator("#recipe-problems")).ToHaveCountAsync(0); // it works as it is
        foreach (var step in new[] { 3, 4 })
        {
            await Step(page, step).Locator("summary").ClickAsync();
            await WriteAsync(Step(page, step).Locator("input[max='8192']"), "16"); // the toy never stops by itself
        }
        await page.Locator("#recipe-model").SelectOptionAsync(Toy);
        await page.Locator("#recipe-test").ClickAsync();
        await page.Locator("#agree").ClickAsync();
        await Assertions.Expect(page.Locator("#recipe-progress")).ToBeVisibleAsync();
        await app.ShotAsync("recipe-runs");
        await Assertions.Expect(page.Locator("[data-tried]")).ToHaveCountAsync(3, new() { Timeout = 150_000 });
        await Assertions.Expect(page.Locator("#recipe-error")).ToHaveCountAsync(0);

        await WriteAsync(page.Locator("#recipe-rows"), "500");
        await page.Locator("#recipe-run").ClickAsync();
        await Assertions.Expect(page.Locator("#recipe-progress .note")).ToContainTextAsync(new Regex("^[1-9]\\d* of 500 made"), new() { Timeout = 90_000 });
        await page.EvaluateAsync("location.hash = '#/recipes'"); // it goes on without its page
        await Assertions.Expect(page.Locator("#my-recipes")).ToContainTextAsync("running");
        await page.Locator("#my-recipes a").ClickAsync();
        await page.Locator("#recipe-stop").ClickAsync();
        await Assertions.Expect(page.Locator("#recipe-note")).ToContainTextAsync("What was made until then is kept.", new() { Timeout = 60_000 });
        await Assertions.Expect(page.Locator("#recipe [data-result]")).ToHaveCountAsync(1);
        app.AssertClean();
    }

    /// <summary>The service is played here. The real one is asked in no test.</summary>
    [Fact]
    public async Task A_data_set_from_Hugging_Face_is_gone_through()
    {
        await using var app = await OpenAsync(site, false);
        var page = app.Page;
        Dictionary<string, string> free = new() { ["Access-Control-Allow-Origin"] = "*" };
        var asked = 0;
        await page.RouteAsync("https://datasets-server.huggingface.co/**", route => route.FulfillAsync(new() { Status = 401, Headers = free, Body = "{}" }));
        await page.RouteAsync("https://datasets-server.huggingface.co/splits?dataset=some%2Friddles", route => route.FulfillAsync(new() { ContentType = "application/json", Headers = free, Body = """{"splits":[{"config":"easy","split":"train"},{"config":"hard","split":"train"}]}""" }));
        await page.RouteAsync("https://datasets-server.huggingface.co/rows?dataset=some%2Friddles&**", route =>
        {
            Interlocked.Increment(ref asked);
            var hard = route.Request.Url.Contains("config=hard");
            return route.FulfillAsync(new() { ContentType = "application/json", Headers = free, Body = route.Request.Url.Contains("offset=0") ? $$"""{"features":[],"rows":[{"row":{"riddle":"{{(hard ? "Hard" : "Easy")}} one","solution":"A towel"},"truncated_cells":[]},{"row":{"riddle":"Two","solution":"A river"},"truncated_cells":[]}]}""" : """{"rows":[]}""" });
        });
        await page.Locator("#recipe-ideas a", new() { HasText = "Start from scratch" }).ClickAsync();
        await page.Locator("#recipe-hub summary").ClickAsync();
        await Assertions.Expect(page.Locator("#hub-get")).ToBeDisabledAsync();
        await page.Locator("#hub-name").FillAsync("nobody/nothing");
        await page.Locator("#hub-get").ClickAsync();
        await Assertions.Expect(page.Locator("#recipe-error")).ToContainTextAsync("nobody/nothing couldn't be used. Hugging Face has no public data set with this name.");
        await page.Locator("#hub-name").FillAsync("https://huggingface.co/datasets/some/riddles");
        await page.Locator("#hub-get").ClickAsync();
        await Assertions.Expect(page.Locator("#recipe-file code")).ToHaveTextAsync(["{{riddle}}", "{{solution}}"]);
        await Assertions.Expect(page.Locator("#recipe-rows")).ToHaveValueAsync("2");
        await page.Locator("#hub-part").SelectOptionAsync(new SelectOptionValue { Label = "hard, train" });
        await page.Locator("#hub-get").ClickAsync();
        await Assertions.Expect(page.Locator("#recipe-data")).ToContainTextAsync("hard, train");
        await WriteAsync(page.Locator("#recipe-question"), "{{riddle}}");
        await WriteAsync(page.Locator("#recipe-answer"), "{{solution}}");
        await page.Locator("#recipe-test").ClickAsync();
        await Assertions.Expect(page.Locator("[data-tried='1'] p")).ToHaveTextAsync(["Hard one", "A towel"]);
        await page.Locator("#recipe-file").ScrollIntoViewIfNeededAsync();
        await app.ShotAsync("recipe-hub");

        var recipe = await SavedAsync(page, () => page.Locator("#recipe-export").ClickAsync());
        await page.EvaluateAsync("location.hash = '#/recipes'");
        var before = asked;
        await page.Locator("#recipe-import").SetInputFilesAsync(new FilePayload { Name = "good.json", MimeType = "application/json", Buffer = System.Text.Encoding.UTF8.GetBytes(recipe) });
        await page.Locator("#recipe-test").ClickAsync(); // it fetches the rows by itself
        await Assertions.Expect(page.Locator("[data-tried='1'] p")).ToHaveTextAsync(["Hard one", "A towel"]);
        Assert.True(asked > before);
        app.AssertClean(problem => problem.Contains("401")); // the browser tells of it by itself
    }

    /// <summary>A small real model reads a document, asks and answers about it, and judges its own work.</summary>
    [RealChipFact]
    public async Task A_real_model_makes_examples_of_a_document()
    {
        await using var app = await AppRig.OpenOnDiskAsync(site);
        var page = app.Page;
        await page.EvaluateAsync("location.hash = '#/recipes/new/document'");
        await page.Locator("#recipe-files").SetInputFilesAsync(new FilePayload { Name = "ship.txt", MimeType = "text/plain", Buffer = System.Text.Encoding.UTF8.GetBytes(
            string.Join("\n\n", "The Blue Heron is a sailing ship. Mira built it in the harbor of Lund in 1931. It has two masts and a green hull.".PadRight(400), "The cook of the Blue Heron is called Tom. He rings the bell twice when dinner is ready, and nobody may be late.".PadRight(400), "In winter the ship lies in Oslo, where its sails are repaired by a workshop on the west pier.")) });
        await Assertions.Expect(page.Locator("#recipe-problems")).ToHaveCountAsync(0);
        await page.Locator("#recipe-model").SelectOptionAsync("qwen3:0.6b-q8_0");
        await page.Locator("#recipe-test").ClickAsync();
        await page.Locator("#agree").ClickAsync();
        await VoiceTests.UntilAsync(app, "document.querySelectorAll('[data-tried]').length === 3 || document.querySelector('#recipe-error') !== null", 600);
        foreach (var row in await page.Locator("[data-tried]").AllAsync())
        {
            await row.Locator("summary").ClickAsync();
            output.WriteLine(await row.InnerTextAsync() + "\n");
        }
        await app.ShotAsync("recipe-real");
        Assert.True(await page.Locator("[data-tried] mark").CountAsync() > 0, "every row was left out");
        app.AssertClean();
    }

    /// <summary>Every one of them is ready to use, or says which file it needs.</summary>
    [Fact]
    public async Task The_ready_made_ones_are_in_order()
    {
        await using var app = await OpenAsync(site, false);
        var page = app.Page;
        await Assertions.Expect(page.Locator("#recipes")).ToHaveAttributeAsync("data-looked", "yes");
        var ideas = await page.Locator("#recipe-ideas a").EvaluateAllAsync<string[]>("all => all.map(a => a.getAttribute('href'))");
        Assert.Equal(6, ideas.Length);
        foreach (var idea in ideas.Where(i => !i.EndsWith("/empty", StringComparison.Ordinal)))
        {
            await page.EvaluateAsync("to => location.hash = to", idea);
            await Assertions.Expect(page).ToHaveURLAsync(new Regex("#/recipes/[0-9a-f]{32}$"));
            await Assertions.Expect(page.Locator("#recipe-make")).ToBeVisibleAsync();
            var needs = await page.Locator("#recipe [role=alert]").AllInnerTextsAsync();
            if (idea.EndsWith("/document", StringComparison.Ordinal))
            {
                await page.Locator("[data-step='2']").ScrollIntoViewIfNeededAsync();
                await app.ShotAsync("recipe-yes-or-no");
            }
            Assert.True(needs.Count == 0 || needs is ["Choose the file that this recipe should go through."], $"{idea}: {string.Join(" | ", needs)}");
        }
        app.AssertClean();
    }
}
