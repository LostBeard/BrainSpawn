using System.Text.Json;
using BrainSpawn.TestTools;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;
using Microsoft.Playwright;

// Four browsers with emulated chips at once made a PC with 8 GB stand still for seconds, and whatever was waited for then failed.
[assembly: CollectionBehavior(MaxParallelThreads = 2)]

namespace BrainSpawn.Web.Tests;

/// <summary>
/// Serves a published release build, or drives the live site: BRAINSPAWN_URL is an address to test, BRAINSPAWN_SITE a published wwwroot
/// (default: artifacts/web/wwwroot at the repository root). BROWSER_CHANNEL=chrome uses the installed Chrome.
/// </summary>
public sealed class Site : IAsyncLifetime
{
    WebApplication? _app;
    IPlaywright? _playwright;
    Tunnel? _tunnel;

    public IBrowser Browser { get; private set; } = null!;
    public string Url { get; private set; } = "";

    public async Task InitializeAsync()
    {
        Url = Environment.GetEnvironmentVariable("BRAINSPAWN_URL") is { Length: > 0 } live ? live.TrimEnd('/') + "/" : await ServeAsync();
        if (BrowserStack.Wanted && _app is not null)
        {
            _tunnel = await Tunnel.StartAsync(new Uri(Url).Port);
            Url = Url.Replace("127.0.0.1", "localhost");
        }
        _playwright = await Playwright.CreateAsync();
        Assertions.SetDefaultExpectTimeout(15_000); // the emulated chip takes the processor away from everything else
        Browser = BrowserStack.Wanted ? await BrowserStack.ConnectAsync(_playwright, _tunnel) : await _playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Channel = Channel, Args = Arguments });
    }

    // "chromium" is the full browser. The default would be the headless shell, which has no WebGPU.
    static string Channel => Environment.GetEnvironmentVariable("BROWSER_CHANNEL") ?? "chromium";

    // SwiftShader is Chromium's software graphics chip: real WebGPU, also on a machine with none. BRAINSPAWN_GPU=real uses this machine's own chip. Of two, Windows gives a browser the weak one: "strong" brings the other.
    // The microphone plays a recording, to those who are allowed to hear it.
    // BRAINSPAWN_NETLOG is a folder in which each browser writes down what its network and its cache do.
    static string[] Arguments => ["--enable-unsafe-webgpu", "--use-fake-device-for-media-stream", $"--use-file-for-fake-audio-capture={Path.Combine(RepositoryRoot(), "tests", "sounds", "bread.wav")}", .. Environment.GetEnvironmentVariable("BRAINSPAWN_GPU") is "real" or "strong" ? (Environment.GetEnvironmentVariable("BRAINSPAWN_GPU") == "strong" ? ["--force_high_performance_gpu"] : Array.Empty<string>()) : ["--use-webgpu-adapter=swiftshader"],
        .. Environment.GetEnvironmentVariable("BRAINSPAWN_NETLOG") is { Length: > 0 } folder ? [$"--log-net-log={Path.Combine(folder, $"{DateTime.Now:HHmmss}-{Guid.NewGuid():N}.json")}"] : Array.Empty<string>()];

    /// <summary>
    /// A window with its profile on the disk, as users have. The others are private windows: those keep every file in memory, so room for a model of 2 GB is only there
    /// while the machine has that much memory left.
    /// </summary>
    public Task<IBrowserContext> OpenOnDiskAsync(string profile) =>
        _playwright!.Chromium.LaunchPersistentContextAsync(profile, new BrowserTypeLaunchPersistentContextOptions { Channel = Channel, Args = Arguments });

    async Task<string> ServeAsync()
    {
        var root = Path.GetFullPath(Environment.GetEnvironmentVariable("BRAINSPAWN_SITE") ?? Path.Combine(RepositoryRoot(), "artifacts", "web", "wwwroot"));
        if (!File.Exists(Path.Combine(root, "index.html")))
            throw new InvalidOperationException($"No published site at '{root}'. Run: dotnet publish src/BrainSpawn.Web -c Release -o artifacts/web");
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        _app = builder.Build();
        var files = new PhysicalFileProvider(root);
        var types = new FileExtensionContentTypeProvider();
        types.Mappings[".dat"] = types.Mappings[".bcmap"] = "application/octet-stream";
        _app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = files });
        _app.UseStaticFiles(new StaticFileOptions { FileProvider = files, ContentTypeProvider = types });
        await _app.StartAsync();
        return _app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First().TrimEnd('/') + "/";
    }

    public static string RepositoryRoot()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "BrainSpawn.slnx"))) folder = folder.Parent;
        return folder?.FullName ?? throw new InvalidOperationException("BrainSpawn.slnx was not found above the test's folder.");
    }

    public async Task DisposeAsync()
    {
        if (Browser is not null) await Browser.DisposeAsync();
        _playwright?.Dispose();
        _tunnel?.Dispose();
        if (_app is not null) await _app.DisposeAsync();
    }
}

static class Chatting
{
    /// <summary>
    /// Presses Stop as soon as the answer has so many characters. From inside the page: the story toy tells a whole story in three seconds, and a click from here may take longer on a
    /// busy machine.
    /// </summary>
    public static Task StopAsync(this IPage page, int characters = 1) => page.WaitForFunctionAsync("""
        characters => {
            const stop = document.querySelector('#stop');
            if (!stop || (document.querySelector('.writing > .prose')?.innerText.trim().length ?? 0) < characters) return false;
            stop.click();
            return true;
        }
        """, characters, new() { Timeout = 180_000 });
}

/// <summary>One browser profile with one page of the app, and everything it complained about.</summary>
public sealed class AppRig : IAsyncDisposable
{
    readonly List<string> _problems = [];

    public required IBrowserContext Context { get; init; }
    public required string Url { get; init; }
    public IPage Page { get; private set; } = null!;
    string? _profile;
    bool _shared;

    /// <summary>With a profile on the disk (<see cref="Site.OpenOnDiskAsync"/>). On a remote Mac that is the window which is open there already: private ones take no file above 2 GB.</summary>
    public static async Task<AppRig> OpenOnDiskAsync(Site site)
    {
        if (BrowserStack.Wanted)
        {
            var window = new AppRig { Context = site.Browser.Contexts[0], Url = site.Url, _shared = true };
            var empty = await window.Context.NewPageAsync();
            await (await window.Context.NewCDPSessionAsync(empty)).SendAsync("Storage.clearDataForOrigin", new() { ["origin"] = new Uri(site.Url).GetLeftPart(UriPartial.Authority), ["storageTypes"] = "all" }); // what another test has left
            await empty.CloseAsync();
            await window.OpenPageAsync();
            await window.Page.SetViewportSizeAsync(1280, 860);
            return window;
        }
        var profile = Path.Combine(Site.RepositoryRoot(), "_testresults", "profiles", Guid.NewGuid().ToString("N"));
        var rig = new AppRig { Context = await site.OpenOnDiskAsync(profile), Url = site.Url, _profile = profile };
        await rig.OpenPageAsync();
        return rig;
    }

    public static async Task<AppRig> OpenAsync(Site site, string route = "", ColorScheme scheme = ColorScheme.Dark, int width = 1280, int height = 860, bool phone = false, Outside? outside = null)
    {
        var context = await site.Browser.NewContextAsync(new BrowserNewContextOptions
        {
            ColorScheme = scheme,
            ViewportSize = new ViewportSize { Width = width, Height = height },
            IsMobile = phone,
            HasTouch = phone,
            DeviceScaleFactor = phone ? 2 : 1,
            Proxy = outside is null ? null : new Proxy { Server = outside.Address, Bypass = "127.0.0.1" },
        });
        var rig = new AppRig { Context = context, Url = site.Url };
        await rig.OpenPageAsync(route);
        return rig;
    }

    public async Task OpenPageAsync(string route = "")
    {
        Page = await Context.NewPageAsync();
        Page.Console += (_, m) => { if (m.Type is "error" or "warning" && !m.Text.Contains("GL Driver Message (OpenGL, Performance") && !IsMissingPage(m.Location)) _problems.Add($"{m.Type}: {m.Text}"); Tell($"{m.Type}: {m.Text}"); };
        Page.Request += (_, r) => { lock (_story) _open[r] = _clock.Elapsed.TotalSeconds; };
        Page.RequestFinished += (_, r) => { lock (_story) _open.Remove(r); };
        Page.RequestFailed += (_, r) => { lock (_story) _open.Remove(r); Tell($"failed: {r.Url} {r.Failure}"); };
        Page.Worker += (_, w) => { Tell($"worker: {w.Url}"); w.Close += (_, _) => Tell($"worker ended: {w.Url}"); };
        Page.WebSocket += (_, s) =>
        {
            Tell($"socket: {s.Url}");
            s.FrameSent += (_, f) => Tell($"socket sent: {f.Text ?? $"{f.Binary?.Length} bytes"}");
            s.FrameReceived += (_, f) => Tell($"socket received: {f.Text ?? $"{f.Binary?.Length} bytes"}");
            s.SocketError += (_, e) => Tell($"socket error: {e}");
            s.Close += (_, _) => Tell("socket closed");
        };
        Page.PageError += (_, e) => _problems.Add("page error: " + e);
        // Our own server has copies of some models. 404 is its answer for the others, which then come from Hugging Face.
        Page.Response += (_, r) => { if (r.Status >= 400 && !(r.Status == 404 && r.Url.StartsWith("https://models.spawndev.com/") && r.Url.EndsWith("/mirror-manifest.json")) && !IsMissingPage(r.Url)) _problems.Add($"HTTP {r.Status}: {r.Url}"); };
        await Page.GotoAsync(Url + (route.Length > 0 ? "#/" + route : ""));
        await Page.Locator(".shell").WaitForAsync(new LocatorWaitForOptions { Timeout = 60_000 });
    }

    /// <summary>So much room for downloads. Without it a private window has what the browser thinks up: between 428 and 563 MB, measured in 20 of them on a PC with 8 GB.</summary>
    public async Task GiveRoomAsync(long bytes)
    {
        var browser = await Context.NewCDPSessionAsync(Page);
        await browser.SendAsync("Storage.overrideQuotaForOrigin", new() { ["origin"] = new Uri(Page.Url).GetLeftPart(UriPartial.Authority), ["quotaSize"] = bytes });
    }

    readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
    readonly List<string> _story = [];
    readonly Dictionary<IRequest, double> _open = [];
    /// <summary>What the page has said lately, for a failure.</summary>
    public string Story { get { lock (_story) return string.Join('\n', _story.TakeLast(40)); } }
    void Tell(string line) { lock (_story) _story.Add($"{_clock.Elapsed.TotalSeconds:0.0} s {(line.Length > 300 ? line[..300] : line)}"); }

    /// <summary>Reloads the page and waits until the app is there. That takes a second or two, on a busy machine four. If it takes longer, the failure says what the page was doing.</summary>
    public async Task ReloadAsync(int seconds = 15)
    {
        lock (_story) { _story.Clear(); _open.Clear(); _clock.Restart(); }
        await Page.ReloadAsync();
        Tell("loaded");
        try { await Page.Locator(".shell").WaitForAsync(new() { Timeout = seconds * 1000 }); return; }
        catch (TimeoutException) { }
        string story;
        lock (_story) story = $"{string.Join('\n', _story.TakeLast(30))}\nnot answered yet: {string.Join(", ", _open.Select(o => $"{o.Key.Url} since {o.Value:0.0} s"))}";
        try { await Page.Locator(".shell").WaitForAsync(new() { Timeout = 60_000 }); story += $"\nIt was there after {_clock.Elapsed.TotalSeconds:0.0} s."; }
        catch (TimeoutException) { story += "\nIt was not there after 75 s either."; }
        lock (_story) throw new TimeoutException($"The app did not start within {seconds} s of a reload.\n{story}\n--- all of it:\n{string.Join('\n', _story.TakeLast(60))}");
    }

    /// <summary>Not every model has a page that describes it, and nobody knows before asking (404; 401 where there is no such model, as in some tests).</summary>
    static bool IsMissingPage(string url) => url.StartsWith("https://huggingface.co/") && url.Contains("/raw/main/README.md");

    /// <param name="expected">What has to go wrong in this test, and only that.</param>
    public void AssertClean(Func<string, bool>? expected = null)
    {
        var problems = _problems.Where(p => expected?.Invoke(p) != true).ToList();
        Assert.True(problems.Count == 0, string.Join('\n', problems));
    }

    /// <summary>Saves a picture when BRAINSPAWN_SHOTS names a folder. What a picture is worth taking of has to fit the window, too.</summary>
    public async Task ShotAsync(string name)
    {
        var outside = await Page.EvaluateAsync<string[]>("""
            () => {
                const rolls = e => { for (let p = e.parentElement; p && p !== document.body && p.tagName !== 'MAIN'; p = p.parentElement) if (getComputedStyle(p).overflowX !== 'visible') return true; return false; };
                return [...document.querySelectorAll('main *')].filter(e => e.getClientRects().length && e.getBoundingClientRect().right > innerWidth + 1 && !rolls(e)).slice(0, 5).map(e => e.outerHTML.slice(0, 120));
            }
            """);
        Assert.True(outside.Length == 0, $"{name}: sticks out to the right: {string.Join(" | ", outside)}");
        if (Environment.GetEnvironmentVariable("BRAINSPAWN_SHOTS") is { Length: > 0 } folder)
        {
            var how = new PageScreenshotOptions { Path = Path.Combine(folder, name + ".png") };
            try { await Page.ScreenshotAsync(how); }
            catch (PlaywrightException e) when (e.Message.Contains("Unable to capture screenshot")) { await Task.Delay(1000); await Page.ScreenshotAsync(how); } // the browser's own trouble on a busy computer, seen once at GitHub
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_shared) { await Page.CloseAsync(); return; } // the browser would go with its own window
        await Context.DisposeAsync();
        if (_profile is not null) Directory.Delete(_profile, recursive: true);
    }
}

/// <summary>
/// A real Mac on BrowserStack (Apple Silicon, so real WebGPU) instead of the browser here: BRAINSPAWN_REMOTE=mac, with BRAINSPAWN_URL set to a
/// public address, or with BROWSERSTACK_LOCAL (<see cref="Tunnel"/>) for the site of this computer. The credentials never appear in an error message.
/// </summary>
static class BrowserStack
{
    public static bool Wanted => Environment.GetEnvironmentVariable("BRAINSPAWN_REMOTE") == "mac";

    public static async Task<IBrowser> ConnectAsync(IPlaywright playwright, Tunnel? tunnel)
    {
        var (user, key) = (Tunnel.Credential("BROWSERSTACK_USERNAME"), Tunnel.Credential("BROWSERSTACK_ACCESS_KEY"));
        var wanted = new Dictionary<string, string>
        {
            ["browser"] = "chrome", ["browser_version"] = "latest", ["os"] = "OS X", ["os_version"] = "Golden Gate",
            ["name"] = "Mac", ["build"] = "WebGPU",
            ["browserstack.username"] = user, ["browserstack.accessKey"] = key, ["browserstack.idleTimeout"] = "300",
        };
        if (tunnel is not null) (wanted["browserstack.local"], wanted["browserstack.localIdentifier"]) = ("true", tunnel.Name);
        var caps = JsonSerializer.Serialize(wanted);
        try
        {
            return await playwright.Chromium.ConnectOverCDPAsync("wss://cdp.browserstack.com/puppeteer?caps=" + Uri.EscapeDataString(caps), new() { Timeout = 180_000 }); // Chrome's own protocol: Playwright's knows private windows only
        }
        catch (PlaywrightException ex)
        {
            var message = ex.Message;
            foreach (var secret in new[] { user, key }) message = message.Replace(secret, "***").Replace(Uri.EscapeDataString(secret), "***");
            throw new InvalidOperationException("BrowserStack: " + message); // without the original, which holds the address with the key
        }
    }
}
