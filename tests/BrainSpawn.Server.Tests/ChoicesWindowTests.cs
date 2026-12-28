using System.Text.Json;
using BrainSpawn.Brain;
using Microsoft.Playwright;
using Xunit.Abstractions;

namespace BrainSpawn.Server.Tests;

/// <summary>The settings of one model, on the Models page of the app's window.</summary>
public sealed class ChoicesWindowTests(ITestOutputHelper output)
{
    static readonly string? Device = Environment.GetEnvironmentVariable("BRAINSPAWN_DEVICE") is { Length: > 0 } name ? name : null;
    const string Toy = "tinystories:260k";
    const string Large = "hf.co/unsloth/Qwen4-35B-A3B-GGUF:UD-Q4_K_XL";

    /// <summary>With the app's server and a real model of 1 MB.</summary>
    [WindowFact]
    public async Task What_is_chosen_on_the_Models_page_is_what_the_model_runs_with()
    {
        await using var app = await WindowAsync(null);
        var page = app.Page;
        var row = page.Locator($"#models [data-model='{Toy}']");
        await row.Locator("[data-settings]").ClickAsync(new() { Timeout = 60_000 });
        var choices = page.Locator($"[data-choices='{Toy}']");
        var said = choices.GetByRole(AriaRole.Status);
        await Assertions.Expect(said).ToHaveTextAsync("Changes count from the next answer.");
        await Assertions.Expect(choices.Locator("[data-choice=experts]")).ToHaveCountAsync(0); // it has none
        await Assertions.Expect(choices.Locator("[data-choice=reset]")).ToHaveCountAsync(0);
        Assert.Equal(["As in Settings", "2,048 tokens"], await choices.Locator("[data-choice=chat] option").AllInnerTextsAsync());

        await choices.Locator("[data-choice=chat]").SelectOptionAsync("2048");
        await choices.Locator("[data-choice=kv]").SelectOptionAsync("32");
        await choices.Locator("[data-choice=drafts]").SelectOptionAsync("2");
        await Assertions.Expect(choices.Locator("[data-choice=reset]")).ToBeVisibleAsync();
        await UntilAsync(() => app.Chosen(Toy) == new ModelChoice(2048, 32, 0, false));

        await row.GetByRole(AriaRole.Button, new() { Name = "Use", Exact = true }).ClickAsync();
        await page.EvaluateAsync("location.hash = '#/'");
        await page.Locator("#composer").FillAsync("Tell me about a dog");
        await page.Keyboard.PressAsync("Enter");
        await Assertions.Expect(page.Locator(".message.assistant:not(.writing)")).ToHaveCountAsync(1, new() { Timeout = 200_000 });
        await page.EvaluateAsync("location.hash = '#/models'");
        await row.Locator("[data-settings]").ClickAsync();
        await Assertions.Expect(said).ToHaveTextAsync("Loaded with 2,048 tokens, 32-bit chat memory, predicts one word at a time. Changes count from the next answer.", new() { Timeout = 20_000 });
        await Assertions.Expect(choices.Locator("[data-choice=kv]")).ToHaveValueAsync("32");
        await choices.ScrollIntoViewIfNeededAsync();
        await app.ShotAsync("choices-toy");

        await choices.Locator("[data-choice=reset]").ClickAsync();
        await Assertions.Expect(choices.Locator("[data-choice=kv]")).ToHaveValueAsync("0");
        await Assertions.Expect(choices.Locator("[data-choice=drafts]")).ToHaveValueAsync("0");
        await UntilAsync(() => app.Chosen(Toy) is null || app.Chosen(Toy) == ModelChoice.Automatic);
        app.AssertClean();
    }

    /// <summary>No test machine can load Qwen 4, so the page is told that it is there and how it was loaded. What a choice does to the engine is not tested here.</summary>
    [WindowFact]
    public async Task A_mixture_of_experts_has_a_setting_for_them_and_says_when_it_runs_from_the_file()
    {
        await using var app = await WindowAsync(state => state with
        {
            Memory = 10_950_000_000,
            Models = [.. state.Models.Where(m => m.Name != Large).Select(m => m with { TooLarge = false }), new ModelState(Large, 36_616_810_784, true, true, Chat: 262_144) { Choice = new(262_144, 0, 4_000_000_000), Run = new(262_144, 16, true, 3_900_000_000, true) }],
        });
        var page = app.Page;
        var row = page.Locator($"#models [data-model='{Large}']");
        await Assertions.Expect(row.Locator("[data-from-file]")).ToContainTextAsync("This model is slow right now", new() { Timeout = 60_000 });
        await row.Locator("[data-settings]").ClickAsync();
        var choices = page.Locator($"[data-choices='{Large}']");
        await Assertions.Expect(choices.Locator("[data-choice=experts] option:checked")).ToHaveTextAsync("4 GB");
        await Assertions.Expect(choices.Locator("[data-choice=chat] option:checked")).ToHaveTextAsync("262,144 tokens");
        await Assertions.Expect(choices.Locator("[data-choice=chat] option").Last).ToHaveTextAsync("1,048,576 tokens");
        await Assertions.Expect(choices.GetByRole(AriaRole.Status)).ToHaveTextAsync("Loaded with 262,144 tokens, 16-bit chat memory, 3.9 GB for experts, predicts several words at once. Changes count from the next answer.");
        await row.EvaluateAsync("e => e.scrollIntoView({ block: 'start' })");
        await app.ShotAsync("choices-experts");
        await page.SetViewportSizeAsync(390, 1100);
        await Assertions.Expect(page.Locator("#sidebar")).Not.ToBeInViewportAsync(); // it slides away
        await row.EvaluateAsync("e => e.scrollIntoView({ block: 'start' })");
        await app.ShotAsync("choices-experts-narrow");
        Assert.Equal(0, await page.EvaluateAsync<int>("Math.max(...[document.documentElement, document.querySelector('main')].map(e => e.scrollWidth - e.clientWidth))"));
        app.AssertClean();
    }

    static async Task UntilAsync(Func<bool> so)
    {
        for (var i = 0; i < 200 && !so(); i++) await Task.Delay(50);
        Assert.True(so());
    }

    /// <summary>The Models page in a window, with the toy downloaded.</summary>
    async Task<Window> WindowAsync(Func<BrainState, BrainState>? instead)
    {
        var rig = await ServerRig.StartAsync(Device);
        Assert.True(await rig.Brain.DownloadAsync(Toy));
        for (var i = 0; !(await rig.Brain.StateAsync()).Models.Single(m => m.Name == Toy).Complete; i++)
        {
            Assert.True(i < 1200, "The toy was not downloaded within a minute.");
            await Task.Delay(50);
        }
        var people = new AssistantsHost(rig.DataPath, line => { });
        var server = await AppServer.StartAsync(WindowFactAttribute.Web, rig.Data, new ServerRig.Desktop(), brain: rig.Brain, assistants: people, workshop: rig.Workshop, school: rig.School);
        var playwright = await Playwright.CreateAsync();
        var browser = await playwright.Chromium.LaunchAsync(new() { Channel = "chromium" });
        var page = await (await browser.NewContextAsync(new() { ColorScheme = ColorScheme.Dark, ViewportSize = new() { Width = 1280, Height = 860 } })).NewPageAsync();
        var window = new Window(rig, people, server, playwright, browser, page, output);
        if (instead is not null)
            await page.RouteAsync("**/brain/models", async route =>
            {
                if (route.Request.Method != "GET") { await route.ContinueAsync(); return; }
                var answer = await route.FetchAsync();
                var state = JsonSerializer.Deserialize(await answer.TextAsync(), BrainJson.Default.BrainState)!;
                await route.FulfillAsync(new() { Response = answer, Body = JsonSerializer.Serialize(instead(state), BrainJson.Default.BrainState) });
            });
        await page.GotoAsync(server.WindowAddress);
        await page.Locator(".shell").WaitForAsync(new() { Timeout = 60_000 });
        await page.EvaluateAsync("location.hash = '#/models'");
        return window;
    }

    sealed class Window : IAsyncDisposable
    {
        readonly ServerRig _rig;
        readonly AssistantsHost _people;
        readonly AppServer _server;
        readonly IPlaywright _playwright;
        readonly IBrowser _browser;
        readonly List<string> _wrong = [];

        public Window(ServerRig rig, AssistantsHost people, AppServer server, IPlaywright playwright, IBrowser browser, IPage page, ITestOutputHelper output)
        {
            (_rig, _people, _server, _playwright, _browser, Page) = (rig, people, server, playwright, browser, page);
            page.PageError += (_, e) => { lock (_wrong) _wrong.Add(e); };
            page.Response += (_, r) => { if (r.Status >= 400 && !r.Url.Contains("/brain/hive")) lock (_wrong) _wrong.Add($"{r.Status} {r.Url}"); }; // this server is in no hive
            page.Console += (_, m) =>
            {
                if (m.Type == "error" && !m.Text.Contains("Failed to load resource")) lock (_wrong) _wrong.Add(m.Text);
                try { output.WriteLine($"{m.Type}: {m.Text}"); } catch (InvalidOperationException) { } // the test is over
            };
        }

        public IPage Page { get; }

        /// <summary>As it is written in the settings on the disk.</summary>
        public ModelChoice? Chosen(string model) => new DataFolder(_rig.Data.Path).Settings.Models.GetValueOrDefault(model);

        public void AssertClean() { lock (_wrong) Assert.Empty(_wrong); }

        public async Task ShotAsync(string name)
        {
            if (Environment.GetEnvironmentVariable("BRAINSPAWN_SHOTS") is { Length: > 0 } folder) await Page.ScreenshotAsync(new() { Path = Path.Combine(Directory.CreateDirectory(folder).FullName, name + ".png") });
        }

        public async ValueTask DisposeAsync()
        {
            await _browser.DisposeAsync();
            _playwright.Dispose();
            await _server.DisposeAsync();
            await _people.DisposeAsync();
            await _rig.DisposeAsync();
        }
    }
}
