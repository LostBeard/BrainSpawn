using Microsoft.Playwright;

namespace BrainSpawn.Web.Tests;

public class DeviceCheckTests(Site site) : IClassFixture<Site>
{
    static async Task FinishAsync(AppRig app) =>
        await Assertions.Expect(app.Page.Locator("#verdict")).ToBeVisibleAsync(new() { Timeout = 90_000 });

    static async Task<Dictionary<string, string>> StatesAsync(AppRig app)
    {
        var states = new Dictionary<string, string>();
        foreach (var step in await app.Page.Locator("[data-step]").AllAsync())
            states[(await step.GetAttributeAsync("data-step"))!] = (await step.GetAttributeAsync("data-state"))!;
        return states;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Every_step_works_and_the_report_survives_a_reload(bool phone)
    {
        await using var app = await AppRig.OpenAsync(site, "device", phone ? ColorScheme.Light : ColorScheme.Dark, phone ? 390 : 1280, phone ? 780 : 860, phone);
        await app.Page.Locator("#run").ClickAsync();
        await FinishAsync(app);
        // BrowserStack's Macs do not resolve the .local names browsers use for local addresses: there the connection needs the server, as a hive has.
        if (BrowserStack.Wanted && (await StatesAsync(app))["webrtc"] == "Unclear")
        {
            await app.Page.Locator("#with-server").ClickAsync();
            await Assertions.Expect(app.Page.Locator("[data-step=webrtc]")).ToContainTextAsync("with a connection server's help", new() { Timeout = 20_000 });
            await FinishAsync(app);
        }
        await app.ShotAsync($"device-done-{(phone ? "phone" : "desktop")}");
        var states = await StatesAsync(app);
        var report = await app.Page.Locator("#report").TextContentAsync();
        Assert.True(states.Count == 7 && states.Values.All(s => s == "Passed"), report);
        Assert.Contains("65,536 numbers computed and checked", report);
        app.AssertClean();

        await app.Page.ReloadAsync();
        await Assertions.Expect(app.Page.Locator("#report")).ToHaveTextAsync(report!);
        await Assertions.Expect(app.Page.Locator("#interrupted")).ToHaveCountAsync(0);
        app.AssertClean();
    }

    [Fact]
    public async Task A_step_that_kills_the_page_is_named_on_the_next_visit_and_the_rest_can_run()
    {
        await using var app = await AppRig.OpenAsync(site, "device");
        // The worker's copy of the runtime never arrives, so the page is certain to be inside that step when it dies.
        var hold = true;
        await app.Context.RouteAsync("**/main.classic.js", route => hold ? Task.CompletedTask : route.ContinueAsync());
        await app.Page.Locator("#run").ClickAsync();
        await Assertions.Expect(app.Page.Locator("[data-step=worker]")).ToHaveAttributeAsync("data-state", "Running");
        var crashed = new TaskCompletionSource();
        app.Page.Crash += (_, _) => crashed.TrySetResult();
        _ = app.Page.GotoAsync("chrome://crash").ContinueWith(t => t.Exception);   // a real renderer crash
        await crashed.Task.WaitAsync(TimeSpan.FromSeconds(20));
        hold = false;

        await app.OpenPageAsync("device");
        await Assertions.Expect(app.Page.Locator("#interrupted")).ToContainTextAsync("Background worker");
        await app.ShotAsync("device-after-crash");
        await app.Page.Locator("#rest").ClickAsync();
        await FinishAsync(app);
        var states = await StatesAsync(app);
        Assert.Equal("Interrupted", states["worker"]);
        Assert.Equal("Passed", states["compute"]);
        Assert.Contains("[Interrupted] Background worker", await app.Page.Locator("#report").TextContentAsync());
    }

    [Fact]
    public async Task A_browser_without_webgpu_or_webrtc_gets_a_plain_answer()
    {
        await using var app = await AppRig.OpenAsync(site, "device");
        await app.Context.AddInitScriptAsync("Object.defineProperty(Navigator.prototype, 'gpu', { get: () => undefined }); delete window.RTCPeerConnection;");
        await app.Page.ReloadAsync();
        await app.Page.Locator("#run").ClickAsync();
        await FinishAsync(app);
        var states = await StatesAsync(app);
        Assert.Equal(["Missing", "Missing", "Missing"], [states["gpu"], states["compute"], states["webrtc"]]);
        Assert.Equal("Passed", states["worker"]);
        await Assertions.Expect(app.Page.Locator("#verdict")).ToContainTextAsync("No graphics chip for models");
        await app.ShotAsync("device-no-gpu");
        app.AssertClean();
    }

    [Fact]
    public async Task Where_local_names_do_not_resolve_the_connection_is_called_unclear_and_no_server_is_asked()
    {
        await using var app = await AppRig.OpenAsync(site, "device");
        // What a system that cannot resolve .local names does with them: such an address leads nowhere. The servers asked for are noted.
        await app.Context.AddInitScriptAsync("""
            const add = RTCPeerConnection.prototype.addIceCandidate;
            RTCPeerConnection.prototype.addIceCandidate = function (c) { return c?.candidate?.includes('.local') ? Promise.resolve() : add.call(this, c); };
            window.askedServers = [];
            window.RTCPeerConnection = new Proxy(RTCPeerConnection, { construct(t, a) { askedServers.push(...(a[0]?.iceServers ?? []).map(s => [s.urls].flat()[0])); return new t(...a); } });
            """);
        await app.Page.ReloadAsync();
        await app.Page.Locator("#run").ClickAsync();
        await FinishAsync(app);
        var states = await StatesAsync(app);
        Assert.Equal("Unclear", states["webrtc"]);
        await Assertions.Expect(app.Page.Locator("#verdict")).ToContainTextAsync("May be able to join a hive");
        Assert.Equal(0, await app.Page.EvaluateAsync<int>("askedServers.length"));
        await app.ShotAsync("device-webrtc-unclear");

        await app.Page.Locator("#with-server").ClickAsync();
        await Assertions.Expect(app.Page.Locator("[data-step=webrtc]")).Not.ToHaveAttributeAsync("data-state", "Running", new() { Timeout = 20_000 });
        Assert.Equal("stun:hub.spawndev.com:3478", await app.Page.EvaluateAsync<string>("askedServers[0]"));
        app.AssertClean();
    }

    [Fact]
    public async Task The_graphics_memory_step_runs_on_request_and_keeps_its_result()
    {
        await using var app = await AppRig.OpenAsync(site, "device");
        await app.Page.EvaluateAsync("localStorage.setItem('brainspawn.gpumemory.limit', '384')");
        await app.Page.Locator("#run").ClickAsync();
        await FinishAsync(app);
        await Assertions.Expect(app.Page.Locator("[data-step=gpumemory]")).ToHaveCountAsync(0);
        await app.Page.Locator("#gpumemory").ClickAsync();
        var step = app.Page.Locator("[data-step=gpumemory]");
        await Assertions.Expect(step).ToHaveAttributeAsync("data-state", "Passed", new() { Timeout = 30_000 });
        await Assertions.Expect(step).ToContainTextAsync("384 MB or more");
        await app.Page.ReloadAsync();
        await Assertions.Expect(app.Page.Locator("[data-step=gpumemory]")).ToContainTextAsync("384 MB or more");
        app.AssertClean();
    }
}
