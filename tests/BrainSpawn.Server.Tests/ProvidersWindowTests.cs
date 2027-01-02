using System.Net;
using System.Net.Http.Json;
using BrainSpawn.Brain;
using Microsoft.Playwright;
using Xunit.Abstractions;

namespace BrainSpawn.Server.Tests;

/// <summary>A user adds a provider in the window of the desktop app and chats with its model. The provider is a second BrainSpawn with a real small model.</summary>
public sealed class ProvidersWindowTests(ITestOutputHelper output)
{
    const string Toy = "tinystories:260k", Secret = "sk-not-for-a-page-0123456789";
    static readonly string? Device = Environment.GetEnvironmentVariable("BRAINSPAWN_DEVICE") is { Length: > 0 } name ? name : null;

    [WindowFact]
    public async Task A_provider_is_added_its_model_answers_and_the_page_says_where_the_words_go()
    {
        await using var there = await ServerRig.StartAsync(Device);
        await using var api = await ApiTests.StartAsync(there, ApiTests.FreePort());
        using (var direct = new HttpClient { BaseAddress = new Uri(api.State.Address!) }) Assert.Equal(HttpStatusCode.OK, (await direct.PostAsJsonAsync("/api/pull", new { model = Toy, stream = false })).StatusCode);
        var folder = Directory.CreateTempSubdirectory("brainspawn-provider-").FullName;
        try
        {
            void Log(string line) { try { output.WriteLine(line); } catch (InvalidOperationException) { } } // the test is over
            await using var people = new AssistantsHost(folder, Log);
            await using var server = await AppServer.StartAsync(WindowFactAttribute.Web, new DataFolder(folder), new ServerRig.Desktop(), brain: there.Brain, assistants: people);
            using var playwright = await Playwright.CreateAsync();
            await using var browser = await playwright.Chromium.LaunchAsync(new() { Channel = "chromium" });
            var page = await (await browser.NewContextAsync(new() { ColorScheme = ColorScheme.Dark, ViewportSize = new() { Width = 1280, Height = 860 } })).NewPageAsync();
            page.PageError += (_, error) => Log("PAGE ERROR " + error);
            page.Console += (_, line) => { if (line.Text.Contains("[providers]")) Log("PAGE " + line.Text); };
            async Task ShotAsync(string name) { if (Environment.GetEnvironmentVariable("BRAINSPAWN_SHOTS") is { Length: > 0 } shots) await page.ScreenshotAsync(new() { Path = Path.Combine(shots, name + ".png") }); }
            await page.GotoAsync(server.WindowAddress);
            await page.Locator(".shell").WaitForAsync(new() { Timeout = 60_000 });
            await page.EvaluateAsync("location.hash = '#/models'");

            await page.Locator("#add-provider").ClickAsync();
            await page.Locator("#provider-name").FillAsync("Home");
            await page.Locator("#provider-address").FillAsync("http://127.0.0.1:1");
            await page.Locator("#provider-key").FillAsync(Secret);
            await page.Locator("#provider-look").ClickAsync();
            await Assertions.Expect(page.Locator("#provider-problem")).ToHaveTextAsync("127.0.0.1:1 can't be reached.");
            await page.Locator("#provider-address").FillAsync(api.State.Address!.Replace("http://", ""));
            await page.Locator("#provider-look").ClickAsync();
            var box = page.Locator($"#provider-models input[value='{Toy}']");
            await Assertions.Expect(box).ToBeVisibleAsync();
            await Assertions.Expect(page.Locator("#provider-sent")).ToContainTextAsync($"your messages are sent to {new Uri(api.State.Address!).Authority}");
            await box.CheckAsync();
            await page.Locator("#provider-form").ScrollIntoViewIfNeededAsync();
            await ShotAsync("provider-form");
            await page.Locator("#provider-save").ClickAsync();

            var card = page.Locator("[data-provider='Home']");
            await Assertions.Expect(card).ToContainTextAsync("Runs on this computer");
            await card.ScrollIntoViewIfNeededAsync();
            await ShotAsync("provider-card");
            await card.GetByRole(AriaRole.Button, new() { Name = "Use", Exact = true }).ClickAsync();
            await page.EvaluateAsync("location.hash = '#/'");
            await Assertions.Expect(page.Locator("#model option:checked")).ToHaveTextAsync($"{Toy} at Home");
            await Assertions.Expect(page.Locator("#where")).ToContainTextAsync("in another program");
            await page.Locator("#composer").FillAsync("Once upon a time");
            await page.Locator("#send").ClickAsync();
            await Assertions.Expect(page.Locator(".message.assistant .prose")).ToHaveTextAsync(new System.Text.RegularExpressions.Regex(".{40}"), new() { Timeout = 60_000 });
            if (await page.Locator("#stop").CountAsync() > 0) await page.Locator("#stop").ClickAsync(); // it may write a lot
            await Assertions.Expect(page.Locator("#stop")).ToHaveCountAsync(0, new() { Timeout = 30_000 });
            await Assertions.Expect(page.Locator("#outside")).ToBeVisibleAsync();
            await Assertions.Expect(page.Locator("#chat-error")).ToHaveCountAsync(0);
            await ShotAsync("provider-chat");

            await page.ReloadAsync(); // the choice lasts, and the page is not told the key
            await Assertions.Expect(page.Locator("#model option:checked")).ToHaveTextAsync($"{Toy} at Home", new() { Timeout = 60_000 });
            Assert.DoesNotContain(Secret, await page.EvaluateAsync<string>("async () => JSON.stringify(localStorage) + await (await fetch('/brain/providers')).text()"));

            // In Anthropic's words, a model chooses its words by itself.
            var kept = Assert.Single(await people.Providers.ProvidersAsync());
            await people.Providers.SaveAsync(kept with { Address = kept.Address + "/messages" });
            await page.ReloadAsync();
            await Assertions.Expect(page.Locator("#model option:checked")).ToHaveTextAsync($"{Toy} at Home", new() { Timeout = 60_000 });
            await page.Locator("#chat-settings-button").ClickAsync();
            await Assertions.Expect(page.Locator("#no-creativity")).ToContainTextAsync("have no effect");
            await ShotAsync("provider-no-creativity");

            // As it comes out of a backup: nothing goes there before the user has looked at it.
            await people.Providers.SaveAsync(kept with { Off = true });
            Assert.Contains("switched off", (await Assert.ThrowsAsync<IOException>(() => people.Providers.SendAsync("home", "{}", default))).Message);
            await page.EvaluateAsync("location.hash = '#/models'");
            await page.ReloadAsync();
            await Assertions.Expect(card).ToContainTextAsync("Switched off", new() { Timeout = 60_000 });
            await Assertions.Expect(card.GetByRole(AriaRole.Button, new() { Name = "Use", Exact = true })).ToHaveCountAsync(0);
            await card.ScrollIntoViewIfNeededAsync();
            await ShotAsync("provider-off");
            await card.GetByRole(AriaRole.Button, new() { Name = "Check and switch on" }).ClickAsync();
            await page.Locator("#provider-look").ClickAsync();
            await Assertions.Expect(box).ToBeCheckedAsync(); // what was chosen is still chosen
            await page.Locator("#provider-save").ClickAsync();
            await Assertions.Expect(card.Locator("[data-model]")).ToHaveCountAsync(1);
            await Assertions.Expect(card.Locator("[data-off]")).ToHaveCountAsync(0);

            await card.GetByRole(AriaRole.Button, new() { Name = "Remove Home" }).ClickAsync();
            await page.Locator("#remove-provider").ClickAsync();
            await Assertions.Expect(card).ToHaveCountAsync(0);
            Assert.Empty(await people.Providers.ProvidersAsync());
        }
        finally { try { Directory.Delete(folder, true); } catch (IOException) { } }
    }
}
