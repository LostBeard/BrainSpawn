using Microsoft.Playwright;

namespace BrainSpawn.Web.Tests;

/// <summary>The toy cannot translate, it writes a story about anything. How the page works, it shows all the same.</summary>
public class TranslateTests(Site site) : IClassFixture<Site>
{
    const string Toy = "tinystories:260k";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_text_is_translated_part_by_part_and_can_be_saved(bool phone)
    {
        await using var app = await AppRig.OpenAsync(site, "translate", phone ? ColorScheme.Light : ColorScheme.Dark, phone ? 390 : 1280, phone ? 780 : 860, phone);
        var (page, start, text, result, note) = (app.Page, app.Page.Locator("#translate-start"), app.Page.Locator("#translate-text"), app.Page.Locator("#translate-result"), app.Page.Locator("#translate-note"));
        await Assertions.Expect(page.Locator("#translate-model")).ToBeEnabledAsync(new() { Timeout = 60_000 });
        await Assertions.Expect(start).ToBeDisabledAsync();
        await Assertions.Expect(page.Locator("#translate-swap")).ToBeDisabledAsync(); // from which language is not known
        await app.ShotAsync($"translate-empty-{(phone ? "phone" : "desktop")}");
        await page.Locator("#translate-model").SelectOptionAsync(Toy);
        await page.Locator("#translate-from").SelectOptionAsync("en");
        await page.Locator("#translate-to").SelectOptionAsync("en");
        await text.FillAsync("The dog ran to the big tree.\n\n---\n\nIt saw a red ball.");
        await Assertions.Expect(page.Locator("#translate-same")).ToBeVisibleAsync();
        await Assertions.Expect(start).ToBeDisabledAsync();
        await page.Locator("#translate-to").SelectOptionAsync("de");
        await start.ClickAsync();
        await Assertions.Expect(page.Locator("#consent")).ToContainTextAsync("Download Story toy (1 MB)?");
        await page.Locator("#agree").ClickAsync();
        await Assertions.Expect(page.Locator("#translate-stop")).ToBeVisibleAsync();
        await page.EvaluateAsync("location.hash = '#/library'"); // it goes on while the user looks at something else
        await Task.Delay(500);
        await page.EvaluateAsync("location.hash = '#/translate'");
        await Assertions.Expect(page.Locator("#translate-save")).ToBeVisibleAsync(new() { Timeout = 180_000 });
        var said = await result.InnerTextAsync();
        Assert.Contains("\n\n---\n\n", said); // what has no words stays as it is
        await Assertions.Expect(result).ToHaveAttributeAsync("lang", "de");
        await Assertions.Expect(text).ToHaveValueAsync("The dog ran to the big tree.\n\n---\n\nIt saw a red ball.");
        Assert.True(await page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= innerWidth"));
        var (copy, save, bar) = (await page.Locator("#translate-copy").BoundingBoxAsync(), await page.Locator("#translate-save").BoundingBoxAsync(), await page.Locator(".translate-bar").BoundingBoxAsync());
        Assert.Equal(copy!.Y, save!.Y); // beside each other
        Assert.Equal(phone, bar!.Y < copy.Y); // on a phone nobody has to go past the translation to translate
        await app.ShotAsync($"translate-done-{(phone ? "phone" : "desktop")}");

        var download = await page.RunAndWaitForDownloadAsync(() => page.Locator("#translate-save").ClickAsync());
        Assert.Equal("Translation.de.txt", download.SuggestedFilename);
        Assert.Equal(said.Trim(), (await File.ReadAllTextAsync(await download.PathAsync())).Trim());

        await page.Locator("#translate-swap").ClickAsync();
        await Assertions.Expect(page.Locator("#translate-from")).ToHaveValueAsync("de");
        await Assertions.Expect(page.Locator("#translate-to")).ToHaveValueAsync("en");
        Assert.Equal(said.Trim(), (await text.InputValueAsync()).Trim());
        await Assertions.Expect(result).ToHaveTextAsync("The translation will appear here.");
        app.AssertClean();
    }

    [Fact]
    public async Task A_document_is_opened_and_a_long_translation_can_be_stopped()
    {
        await using var app = await AppRig.OpenAsync(site, "translate");
        var (page, text) = (app.Page, app.Page.Locator("#translate-text"));
        await Assertions.Expect(page.Locator("#translate-model")).ToBeEnabledAsync(new() { Timeout = 60_000 });
        await page.Locator("#translate-model").SelectOptionAsync(Toy);
        await page.Locator("#translate-files").SetInputFilesAsync(new FilePayload { Name = "story.md", MimeType = "text/markdown", Buffer = System.Text.Encoding.UTF8.GetBytes(string.Join("\n\n", Enumerable.Range(1, 30).Select(i => $"{i}. " + string.Join(" ", Enumerable.Repeat("The dog ran to the big tree and saw a red ball.", 8))))) });
        await Assertions.Expect(page.Locator("#translate-file")).ToHaveTextAsync("story.md");
        Assert.StartsWith("1. The dog ran", await text.InputValueAsync());
        await page.Locator("#translate-start").ClickAsync();
        await page.Locator("#agree").ClickAsync();
        await Assertions.Expect(page.Locator("#translate-note")).ToHaveTextAsync(new System.Text.RegularExpressions.Regex("^Part 1 of 1[0-9]$"), new() { Timeout = 180_000 });
        await app.ShotAsync("translate-working");
        await page.Locator("#translate-stop").ClickAsync();
        await Assertions.Expect(page.Locator("#translate-note")).ToHaveTextAsync("You stopped it here.", new() { Timeout = 30_000 });
        Assert.NotEmpty(await page.Locator("#translate-result").InnerTextAsync());
        await Assertions.Expect(page.Locator("#translate-start")).ToBeEnabledAsync();

        await page.Locator("#translate-files").SetInputFilesAsync(new FilePayload { Name = "photo.bin", MimeType = "application/octet-stream", Buffer = [1, 0, 2, 0, 3] });
        await Assertions.Expect(page.Locator("#translate-failed")).ToContainTextAsync("photo.bin couldn't be opened");
        app.AssertClean();
    }
}
