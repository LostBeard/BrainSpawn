using System.Diagnostics;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace BrainSpawn.Server.Tests;

/// <summary>For tests on a real phone at BrowserStack: BRAINSPAWN_PHONE is a device and its Android ("Samsung Galaxy S25;15.0"), BROWSERSTACK_LOCAL the program of BrowserStack's tunnel.</summary>
public sealed class PhoneFactAttribute : FactAttribute
{
    public static string? Phone => Environment.GetEnvironmentVariable("BRAINSPAWN_PHONE");
    public static string? Tunnel => Environment.GetEnvironmentVariable("BROWSERSTACK_LOCAL");
    public PhoneFactAttribute()
    {
        if (Phone is not { Length: > 0 } || Tunnel is not { Length: > 0 } || ModelsFactAttribute.Folder is not { Length: > 0 }) Skip = "Needs a real phone: set BRAINSPAWN_PHONE, BROWSERSTACK_LOCAL and BRAINSPAWN_TEST_MODELS.";
    }
}

/// <summary>Chrome on a real phone, driven over WebDriver. It sees one port of this computer as its own localhost, and nothing else of it. The credentials never appear in a message.</summary>
sealed class RealPhone : IAsyncDisposable
{
    readonly HttpClient _http;
    readonly Process _tunnel;
    string? _session;

    RealPhone(HttpClient http, Process tunnel) => (_http, _tunnel) = (http, tunnel);

    static string Credential(string name) => (Environment.GetEnvironmentVariable(name) ?? (OperatingSystem.IsWindows() ? Environment.GetEnvironmentVariable(name, EnvironmentVariableTarget.User) : null)) is { Length: > 0 } value ? value : throw new InvalidOperationException(name + " is not set.");

    public static async Task<RealPhone> StartAsync(int port)
    {
        var (user, key, tunnelName) = (Credential("BROWSERSTACK_USERNAME"), Credential("BROWSERSTACK_ACCESS_KEY"), "hive-" + Guid.NewGuid().ToString("N")[..8]);
        var info = new ProcessStartInfo(PhoneFactAttribute.Tunnel!) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in new[] { "--key", key, "--local-identifier", tunnelName, "--only-automate", "--only", $"localhost,{port},0" }) info.ArgumentList.Add(argument);
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var said = new StringBuilder();
        var tunnel = new Process { StartInfo = info, EnableRaisingEvents = true };
        void Hear(string? line)
        {
            if (line is null) return;
            lock (said) said.AppendLine(line);
            if (line.Contains("You can now access your local server")) ready.TrySetResult();
        }
        tunnel.OutputDataReceived += (_, e) => Hear(e.Data);
        tunnel.ErrorDataReceived += (_, e) => Hear(e.Data);
        tunnel.Exited += (_, _) => ready.TrySetException(new InvalidOperationException("The tunnel has ended: " + said.ToString().Replace(key, "***")));
        tunnel.Start();
        tunnel.BeginOutputReadLine();
        tunnel.BeginErrorReadLine();
        var http = new HttpClient { BaseAddress = new Uri("https://hub-cloud.browserstack.com/wd/hub/"), Timeout = TimeSpan.FromMinutes(4) };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{user}:{key}")));
        var phone = new RealPhone(http, tunnel);
        try
        {
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(60));
            var wanted = PhoneFactAttribute.Phone!.Split(';');
            var answer = await phone.SendAsync(HttpMethod.Post, "session", new
            {
                capabilities = new
                {
                    alwaysMatch = new Dictionary<string, object>
                    {
                        ["browserName"] = "chrome",
                        ["bstack:options"] = new Dictionary<string, object>
                        {
                            ["deviceName"] = wanted[0], ["osVersion"] = wanted[1], ["realMobile"] = "true", ["local"] = "true", ["localIdentifier"] = tunnelName,
                            ["buildName"] = "WebRTC", ["sessionName"] = "Android phone", ["idleTimeout"] = 300,
                        },
                    },
                },
            });
            phone._session = answer.GetProperty("sessionId").GetString();
            await phone.SendAsync(HttpMethod.Post, $"session/{phone._session}/timeouts", new { script = 60_000, pageLoad = 180_000 });
            return phone;
        }
        catch
        {
            await phone.DisposeAsync();
            throw;
        }
    }

    async Task<JsonElement> SendAsync(HttpMethod method, string path, object? body)
    {
        using var request = new HttpRequestMessage(method, path) { Content = body is null ? null : JsonContent.Create(body) };
        using var response = await _http.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        JsonElement value;
        try { value = JsonDocument.Parse(text).RootElement.GetProperty("value").Clone(); }
        catch (Exception) { throw new InvalidOperationException($"BrowserStack answered {(int)response.StatusCode} to {method} {path.Split('/')[^1]}: {text[..Math.Min(text.Length, 400)]}"); }
        if (!response.IsSuccessStatusCode) throw new InvalidOperationException($"{path.Split('/')[^1]}: {(value.TryGetProperty("message", out var message) ? message.GetString() : text)}");
        return value;
    }

    public Task OpenAsync(string address) => SendAsync(HttpMethod.Post, $"session/{_session}/url", new { url = address });

    /// <summary>Runs a function's body in the page. A promise is waited for.</summary>
    public Task<JsonElement> RunAsync(string script, params object[] arguments) => SendAsync(HttpMethod.Post, $"session/{_session}/execute/sync", new { script, args = arguments });

    public Task ClickAsync(string selector) => RunAsync("document.querySelector(arguments[0]).click()", selector);

    public Task FillAsync(string selector, string text) => RunAsync("const e = document.querySelector(arguments[0]); e.value = arguments[1]; e.dispatchEvent(new Event('input', { bubbles: true })); e.dispatchEvent(new Event('change', { bubbles: true }));", selector, text);

    /// <summary>Waits until the text of an element matches, and returns it.</summary>
    public async Task<string> TextAsync(string selector, Func<string, bool> right, int seconds = 60)
    {
        var watch = Stopwatch.StartNew();
        string? text = null;
        while (watch.Elapsed.TotalSeconds < seconds)
        {
            text = (await RunAsync("return document.querySelector(arguments[0])?.innerText ?? null", selector)).GetString();
            if (text is not null && right(text)) return text;
            await Task.Delay(700);
        }
        var page = await RunAsync("return document.body.innerText");
        throw new TimeoutException($"{selector} was not as expected after {seconds} s: {text ?? "(not there)"}\n[on the page] {page.GetString()?.ReplaceLineEndings(" | ")}");
    }

    public async Task ShotAsync(string name)
    {
        if (Environment.GetEnvironmentVariable("BRAINSPAWN_SHOTS") is { Length: > 0 } folder)
            await File.WriteAllBytesAsync(Path.Combine(folder, name + ".png"), Convert.FromBase64String((await SendAsync(HttpMethod.Get, $"session/{_session}/screenshot", null)).GetString()!));
    }

    public async ValueTask DisposeAsync()
    {
        if (_session is not null) try { await SendAsync(HttpMethod.Delete, $"session/{_session}", null); } catch (Exception) { } // it ends by itself after five idle minutes
        _http.Dispose();
        if (!_tunnel.HasExited) _tunnel.Kill(entireProcessTree: true); // only the one this test started
        _tunnel.Dispose();
    }
}
