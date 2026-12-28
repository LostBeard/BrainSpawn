using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Microsoft.Playwright;

// One desktop app at a time: they share this user's Start with Windows entry and the screen.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace BrainSpawn.Desktop.Tests;

/// <summary>
/// The real program (BRAINSPAWN_EXE, default artifacts/desktop/BrainSpawn.exe) with a data folder of its own. The tests look into its window
/// through WebView2's debugging port.
/// </summary>
public sealed class DesktopRig(string? executable = null) : IAsyncDisposable
{
    readonly string _folder = Path.Combine(Path.GetTempPath(), "brainspawn-desktop-" + Guid.NewGuid().ToString("N"));
    readonly int _debugPort = FreePort();

    /// <summary>For WebView2, in Chromium's words.</summary>
    public string BrowserArguments { get; init; } = "";

    /// <summary>Where this app answers other programs: not on Ollama's port, which may be in use on the machine of whoever runs the tests.</summary>
    public int ApiPort { get; } = FreePort();
    readonly List<Process> _started = [];
    IPlaywright? _playwright;
    IBrowser? _browser;

    public string Data => Path.Combine(_folder, "data");
    /// <summary>Where this app looks for models that Hugging Face's tools have downloaded.</summary>
    public string HuggingFace => Path.Combine(_folder, "hub");
    public string Log
    {
        get
        {
            var file = Path.Combine(Data, "desktop.log");
            if (!File.Exists(file)) return "(no log)";
            using var reader = new StreamReader(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)); // the app may be writing to it
            return reader.ReadToEnd();
        }
    }

    string Executable { get; } = executable ?? Path.GetFullPath(Environment.GetEnvironmentVariable("BRAINSPAWN_EXE") ?? Path.Combine(Root(), "artifacts", "desktop", "BrainSpawn.exe"));

    public static string Root()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "BrainSpawn.slnx"))) folder = folder.Parent;
        return folder?.FullName ?? throw new InvalidOperationException("BrainSpawn.slnx was not found above the test's folder.");
    }

    public Process Start(params string[] arguments)
    {
        Assert.True(File.Exists(Executable), $"No desktop app at '{Executable}'. Run tools/build-desktop.sh");
        var settings = Path.Combine(Directory.CreateDirectory(Data).FullName, "settings.json");
        if (!File.Exists(settings)) File.WriteAllText(settings, $"{{ \"apiPort\": {ApiPort} }}");
        var info = new ProcessStartInfo(Executable, arguments) { UseShellExecute = false };
        SetEnvironment(info);
        var process = Process.Start(info)!;
        _started.Add(process);
        return process;
    }

    /// <summary>What a BrainSpawn started by the test needs, also when an installer or an update starts it.</summary>
    public void SetEnvironment(ProcessStartInfo info)
    {
        info.Environment["BRAINSPAWN_DATA"] = Data;
        info.Environment["HF_HUB_CACHE"] = HuggingFace; // not the ones of whoever runs the tests
        info.Environment["OLLAMA_MODELS"] = Path.Combine(_folder, "ollama");
        info.Environment["BRAINSPAWN_NETWORK"] = "127.0.0.2"; // where "other devices" are answered, when a test turns that on. No firewall asks about this address.
        info.Environment["BRAINSPAWN_BROWSER_ARGUMENTS"] = $"--remote-debugging-port={_debugPort} {BrowserArguments}";
    }

    /// <summary>
    /// The page in the window, once the app has started in it. The first WebView2 on a fresh computer takes long: on GitHub's it was not there after 30 seconds, two times in all, with the app running and its window open
    /// (2026-12-27 and 28). How long a start takes is not what these tests are about, so it is only written down.
    /// </summary>
    public async Task<IPage> WindowAsync()
    {
        _playwright ??= await Playwright.CreateAsync();
        if (_browser is not null) await _browser.DisposeAsync();
        var clock = Stopwatch.StartNew();
        _browser = await RetryAsync(() => _playwright.Chromium.ConnectOverCDPAsync($"http://127.0.0.1:{_debugPort}"), () => $"WebView2 did not open. The app {(_started.Exists(p => !p.HasExited) ? "runs" : "has ended")}, its log: {Log}", 120);
        if (clock.Elapsed.TotalSeconds > 15) Console.WriteLine($"[desktop] WebView2 took {clock.Elapsed.TotalSeconds:0} seconds to open");
        var page = await RetryAsync(() => Task.FromResult(_browser.Contexts.SelectMany(c => c.Pages).First(p => p.Url.StartsWith("http://127.0.0.1:", StringComparison.Ordinal))), "The window shows no page: " + Log);
        await page.Locator(".shell").WaitForAsync(new() { Timeout = 60_000 });
        return page;
    }

    public async Task WindowGoneAsync() => await RetryAsync(async () =>
    {
        using var client = new TcpClient();
        try { await client.ConnectAsync(IPAddress.Loopback, _debugPort); }
        catch (SocketException) { return true; }
        throw new InvalidOperationException("WebView2 still answers.");
    }, "The window did not close.");

    public static Task<T> RetryAsync<T>(Func<Task<T>> work, string otherwise, int seconds = 30) => RetryAsync(work, () => otherwise, seconds);

    /// <param name="otherwise">Asked for only at the end, so that it can tell what the app has written by then.</param>
    public static async Task<T> RetryAsync<T>(Func<Task<T>> work, Func<string> otherwise, int seconds = 30)
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            try { return await work(); }
            catch (Exception ex) when (watch.Elapsed.TotalSeconds < seconds && ex is not OutOfMemoryException) { await Task.Delay(250); }
            catch (Exception ex) { throw new InvalidOperationException(otherwise(), ex); }
        }
    }

    /// <summary>One below those that Windows gives to whoever asks for any: nobody else takes it before the app does.</summary>
    public static int FreePort()
    {
        while (true)
        {
            var port = Random.Shared.Next(20_000, 45_000);
            try { using var listener = new TcpListener(IPAddress.Loopback, port) { ExclusiveAddressUse = true }; listener.Start(); return port; }
            catch (SocketException) { } // taken, or kept by the system
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_browser is not null) await _browser.DisposeAsync();
        _playwright?.Dispose();
        if (_started.Any(p => !p.HasExited))
        {
            Start("--quit").WaitForExit(10_000);
            foreach (var process in _started.Where(p => !p.WaitForExit(10_000))) process.Kill(entireProcessTree: true); // only ones this test started
        }
        foreach (var process in _started) process.Dispose();
        if (Environment.GetEnvironmentVariable("BRAINSPAWN_SHOTS") is { Length: > 0 } shots) File.WriteAllText(Path.Combine(shots, Path.GetFileName(_folder) + ".log"), Log); // beside the pictures: what the app said
        await RetryAsync(() => { if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true); return Task.FromResult(true); }, "The test's data folder stays in use: " + _folder);
    }
}
