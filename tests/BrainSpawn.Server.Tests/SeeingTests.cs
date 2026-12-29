using System.Text.Json;
using BrainSpawn.Brain;
using BrainSpawn.Web.Tests;
using Microsoft.Playwright;
using Xunit.Abstractions;

namespace BrainSpawn.Server.Tests;

/// <summary>Pictures in a chat, in the app's window, with a real model that sees (Qwen3.5 0.8B). It is taken from BRAINSPAWN_TEST_MODELS, and put there after it was downloaded once.</summary>
public sealed class SeeingTests(ITestOutputHelper output)
{
    static readonly ModelInfo Model = ModelCatalogue.All.First(m => m.Name.Contains("Qwen3.5-0.8B"));
    const string Which = "What color is the circle in this picture? Answer with one word.";

    /// <summary>As somebody has it who downloaded the model before BrainSpawn knew pictures: only the part that sees is fetched, after a question, and then the model sees PNG and JPEG files. Each file is sent once.</summary>
    [ModelsFact]
    public async Task A_model_that_was_here_before_learns_to_see_and_is_sent_each_picture_once()
    {
        var kept = ModelsFactAttribute.Folder!;
        await using var app = await ToyWindow.OpenAsync(output, "", models: folder =>
        {
            foreach (var file in Directory.EnumerateFiles(kept, "*Qwen3.5-0.8B-Q4_K_M*")) File.Copy(file, Path.Combine(folder, Path.GetFileName(file)));
        });
        var page = app.Page;
        if (!(await app.Brain.StateAsync()).Models.Single(m => m.Name == Model.Name).Complete) // the first time ever
        {
            Assert.True(await app.Brain.DownloadAsync(Model.Name));
            await UntilAsync(async () => (await app.Brain.StateAsync()).Models.Single(m => m.Name == Model.Name) is { Complete: true, Sees: true, Download: null }, 900);
            foreach (var file in Directory.EnumerateFiles(app.Brain.Folder, "*Qwen3.5-0.8B-Q4_K_M*")) File.Copy(file, Path.Combine(kept, Path.GetFileName(file)));
            foreach (var file in Directory.EnumerateFiles(app.Brain.Folder, "*mmproj*")) File.Delete(file);
            await page.ReloadAsync();
        }
        var asked = new List<string>();
        page.Request += (_, r) => { if (r.Url.EndsWith("/api/chat")) lock (asked) asked.Add(r.PostData ?? ""); };
        await page.Locator("#model").SelectOptionAsync(Model.Name, new() { Timeout = 60_000 });
        if (await page.Locator("#think").GetAttributeAsync("aria-pressed") == "true") await page.Locator("#think").ClickAsync();

        await page.Locator("#chat-settings-button").ClickAsync(); // a model as small as this one sometimes guesses another color, two of 15 times, unless it takes the likeliest
        await page.Locator("#temperature").FillAsync("0");
        await Assertions.Expect(page.Locator("#chat-settings")).ToContainTextAsync("Creativity: none (0)");
        await page.Locator("#chat-settings-button").ClickAsync();

        await page.Locator("#add-files").SetInputFilesAsync(await DrawnPicture.OfAsync(page, "red"));
        await Assertions.Expect(page.Locator("#attached img")).ToBeVisibleAsync();
        await page.Locator("#composer").FillAsync(Which);
        await app.ShotAsync("see-attached");
        await page.Keyboard.PressAsync("Enter");
        await Assertions.Expect(page.Locator("#consent-title")).ToHaveTextAsync("Download another 205 MB so Qwen3.5 0.8B can see pictures?");
        await app.ShotAsync("see-consent");
        Assert.Empty(asked);
        await page.Locator("#agree").ClickAsync();
        var first = await AnswerAsync(1);
        await app.ShotAsync("see-answer");
        Assert.Contains("red", first, StringComparison.OrdinalIgnoreCase);
        Assert.True((await app.Brain.StateAsync()).Models.Single(m => m.Name == Model.Name).Sees);

        await page.Locator("#add-files").SetInputFilesAsync(await DrawnPicture.OfAsync(page, "blue", "image/jpeg"));
        await page.Locator("#composer").FillAsync(Which);
        await page.Keyboard.PressAsync("Enter");
        Assert.Contains("blue", await AnswerAsync(2), StringComparison.OrdinalIgnoreCase);
        var images = Images(asked[^1]);
        Assert.Equal(2, images.Count);
        Assert.StartsWith("sha256:", images[0]); // it has that one already
        Assert.True(images[1].Length > 1000, images[1]);

        // A large one is kept as it is, and the model is shown one that this device can read in a bearable time.
        await page.Locator("#new-chat").Or(page.Locator(".sidebar").GetByText("New chat")).First.ClickAsync();
        await page.Locator("#add-files").SetInputFilesAsync(await DrawnPicture.OfAsync(page, "green", width: 2400, height: 1600));
        await page.Locator("#composer").FillAsync("Which color has the circle here? Answer with one word.");
        await page.Keyboard.PressAsync("Enter");
        await Assertions.Expect(page.Locator("#activity")).ToContainTextAsync("Looking at your picture", new() { Timeout = 30_000 });
        Assert.Contains("green", await AnswerAsync(1), StringComparison.OrdinalIgnoreCase);
        var shown = Convert.FromBase64String(Images(asked[^1]).Single());
        var (wide, high) = (System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(shown.AsSpan(16)), System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(shown.AsSpan(20)));
        output.WriteLine($"2400 x 1600 was shown as {wide} x {high}");
        Assert.InRange(wide * high, 900_000, (await app.Brain.StateAsync()).Large ? 4 << 20 : 1 << 20);
        await page.Locator(".sidebar").GetByText("What color is the circle").First.ClickAsync();

        // Out of memory, the model has forgotten both. The page notices and sends the files again.
        await app.Brain.FreeAsync();
        await page.Locator("#again").ClickAsync();
        await Assertions.Expect(page.Locator(".message.assistant .versions")).ToBeVisibleAsync(new() { Timeout = 120_000 });
        Assert.Contains("blue", await page.Locator(".message.assistant .prose").Last.InnerTextAsync(), StringComparison.OrdinalIgnoreCase);
        Assert.All(Images(asked[^1]), i => Assert.True(i.Length > 1000, i));

        // After a new start everything is still there.
        await page.ReloadAsync();
        await page.Locator(".sidebar").GetByText("What color is the circle").First.ClickAsync(new() { Timeout = 60_000 });
        await Assertions.Expect(page.Locator(".message.user .pictures img")).ToHaveCountAsync(2);
        await UntilAsync(async () => await page.EvaluateAsync<bool>("[...document.querySelectorAll('.message.user .pictures img')].every(i => i.naturalWidth === 640)"), 20);
        await page.Locator(".message.user .pictures .shown").First.ClickAsync();
        await app.ShotAsync("see-reopened");

        // While the model writes, the next question can bring a picture, too.
        await page.Locator("#composer").FillAsync("Write a long story about a small dog.");
        await page.Keyboard.PressAsync("Enter");
        await Assertions.Expect(page.Locator("#stop")).ToBeVisibleAsync();
        await page.Locator("#add-files").SetInputFilesAsync(await DrawnPicture.OfAsync(page, "yellow"));
        await page.Locator("#composer").FillAsync(Which);
        await page.Keyboard.PressAsync("Enter");
        await Assertions.Expect(page.Locator("#waiting li span")).ToHaveTextAsync(Which + " (with a picture)");
        await Assertions.Expect(page.Locator("#attached")).ToHaveCountAsync(0);
        await app.ShotAsync("see-waiting");
        await Assertions.Expect(page.Locator(".message.assistant.writing .prose")).ToHaveTextAsync(new System.Text.RegularExpressions.Regex("\\w+ \\w+"), new() { Timeout = 120_000 });
        await page.Locator("#stop").ClickAsync();
        await page.Locator("#go-on").ClickAsync(new() { Timeout = 60_000 }); // who stops an answer does not want the next one at once
        Assert.Contains("yellow", await AnswerAsync(4), StringComparison.OrdinalIgnoreCase);

        // Each chat has its own copies, and they go with it.
        Assert.Equal(4, await KeptAsync());
        await page.EvaluateAsync("document.querySelector('[aria-label^=\"Delete the chat Which color\"]').click()");
        await UntilAsync(async () => await KeptAsync() == 3, 20);

        // A model that cannot see gets the text, and the page says so.
        await page.Locator("#model").SelectOptionAsync("tinystories:260k");
        await page.Locator("#composer").FillAsync("Tell me a story");
        await page.Keyboard.PressAsync("Enter");
        await Assertions.Expect(page.Locator("#unseen")).ToHaveTextAsync("Story toy can't see pictures, so it only got the text of this chat.", new() { Timeout = 60_000 });
        Assert.DoesNotContain("images", asked[^1]);

        Assert.True(await app.Brain.DeleteAsync(Model.Name));
        Assert.Empty(Directory.EnumerateFiles(app.Brain.Folder, "*mmproj*"));

        Task<int> KeptAsync() => page.EvaluateAsync<int>("async () => { let n = 0; for await (const _ of (await (await navigator.storage.getDirectory()).getDirectoryHandle('pictures', { create: true })).keys()) n++; return n; }");

        async Task<string> AnswerAsync(int count)
        {
            var answers = page.Locator(".message.assistant:not(.writing) .prose");
            await Assertions.Expect(answers.Or(page.Locator("#chat-error"))).ToHaveCountAsync(count, new() { Timeout = 300_000 });
            if (await page.Locator("#chat-error").CountAsync() > 0) Assert.Fail(await page.Locator("#chat-error").InnerTextAsync());
            await Assertions.Expect(page.Locator("#send")).ToBeVisibleAsync(new() { Timeout = 60_000 });
            var text = await answers.Last.InnerTextAsync();
            output.WriteLine($"{count}: {text} ({await page.Locator(".message.assistant .under .note").Last.InnerTextAsync()})");
            return text;
        }

        static List<string> Images(string body)
        {
            using var json = JsonDocument.Parse(body);
            return [.. json.RootElement.GetProperty("messages").EnumerateArray().SelectMany(m => m.TryGetProperty("images", out var all) ? all.EnumerateArray().Select(i => i.GetString()!).ToList() : [])];
        }
    }

    static async Task UntilAsync(Func<Task<bool>> met, int seconds)
    {
        for (var i = 0; !await met(); i++)
        {
            Assert.True(i < seconds * 4, $"Not within {seconds} seconds.");
            await Task.Delay(250);
        }
    }
}
