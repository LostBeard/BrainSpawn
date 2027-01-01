using System.Text.Json;
using BrainSpawn.Brain;
using Microsoft.Playwright;
using Xunit.Abstractions;

namespace BrainSpawn.Server.Tests;

/// <summary>The app's window with the app's server and a real model of 1 MB, which is downloaded already.</summary>
sealed class ToyWindow : IAsyncDisposable
{
    static readonly string? Device = Environment.GetEnvironmentVariable("BRAINSPAWN_DEVICE") is { Length: > 0 } name ? name : null;
    const string Toy = "tinystories:260k";

    /// <param name="page">Where it opens: "models".</param>
    /// <param name="instead">Changes what the page is told about the models.</param>
    /// <param name="models">Puts more into the folder of the models, before the page opens.</param>
    public static async Task<ToyWindow> OpenAsync(ITestOutputHelper output, string page, int width = 1280, int height = 860, Func<BrainState, BrainState>? instead = null, Action<string>? models = null, ServerRig.Desktop? desktop = null)
    {
        var rig = await ServerRig.StartAsync(Device);
        Assert.True(await rig.Brain.DownloadAsync(Toy));
        for (var i = 0; !(await rig.Brain.StateAsync()).Models.Single(m => m.Name == Toy).Complete; i++)
        {
            Assert.True(i < 1200, "The toy was not downloaded within a minute.");
            await Task.Delay(50);
        }
        models?.Invoke(rig.Brain.Folder);
        var people = new AssistantsHost(rig.DataPath, line => { });
        var server = await AppServer.StartAsync(WindowFactAttribute.Web, rig.Data, desktop ?? new ServerRig.Desktop(), brain: rig.Brain, assistants: people, workshop: rig.Workshop, school: rig.School);
        var playwright = await Playwright.CreateAsync();
        var browser = await playwright.Chromium.LaunchAsync(new() { Channel = "chromium", IgnoreDefaultArgs = ["--hide-scrollbars"] });
        var tab = await (await browser.NewContextAsync(new() { ColorScheme = ColorScheme.Dark, ViewportSize = new() { Width = width, Height = height } })).NewPageAsync();
        var window = new ToyWindow(rig, people, server, playwright, browser, tab, output);
        if (instead is not null)
            await tab.RouteAsync("**/brain/models", async route =>
            {
                if (route.Request.Method != "GET") { await route.ContinueAsync(); return; }
                var answer = await route.FetchAsync();
                var state = JsonSerializer.Deserialize(await answer.TextAsync(), BrainJson.Default.BrainState)!;
                await route.FulfillAsync(new() { Response = answer, Body = JsonSerializer.Serialize(instead(state), BrainJson.Default.BrainState) });
            });
        await tab.GotoAsync(server.WindowAddress);
        await tab.Locator(".shell").WaitForAsync(new() { Timeout = 60_000 });
        await tab.EvaluateAsync($"location.hash = '#/{page}'");
        return window;
    }

    readonly ServerRig _rig;
    readonly AssistantsHost _people;
    readonly AppServer _server;
    readonly IPlaywright _playwright;
    readonly IBrowser _browser;
    readonly List<string> _wrong = [];

    ToyWindow(ServerRig rig, AssistantsHost people, AppServer server, IPlaywright playwright, IBrowser browser, IPage page, ITestOutputHelper output)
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

    public NativeBrain Brain => _rig.Brain;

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
