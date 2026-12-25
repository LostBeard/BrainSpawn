using System.Diagnostics;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using BrainSpawn.TestTools;

namespace BrainSpawn.Server.Tests;

/// <summary>For tests on a real phone at BrowserStack: BRAINSPAWN_PHONE is a device and its Android ("Samsung Galaxy S25;15.0"), BROWSERSTACK_LOCAL the program of BrowserStack's tunnel.</summary>
public sealed class PhoneFactAttribute : FactAttribute
{
    public static string? Phone => Environment.GetEnvironmentVariable("BRAINSPAWN_PHONE");
    public PhoneFactAttribute()
    {
        if (Phone is not { Length: > 0 } || Tunnel.Program is not { Length: > 0 } || ModelsFactAttribute.Folder is not { Length: > 0 }) Skip = "Needs a real phone: set BRAINSPAWN_PHONE, BROWSERSTACK_LOCAL and BRAINSPAWN_TEST_MODELS.";
    }
}

/// <summary>Chrome on a real phone, driven over WebDriver. It sees one port of this computer as its own localhost, and nothing else of it. The credentials never appear in a message.</summary>
sealed class RealPhone : IAsyncDisposable
{
    readonly HttpClient _http;
    readonly Tunnel _tunnel;
    string? _session;

    RealPhone(HttpClient http, Tunnel tunnel) => (_http, _tunnel) = (http, tunnel);

    public static async Task<RealPhone> StartAsync(int port)
    {
        var (user, key) = (Tunnel.Credential("BROWSERSTACK_USERNAME"), Tunnel.Credential("BROWSERSTACK_ACCESS_KEY"));
        var tunnel = await Tunnel.StartAsync(port);
        var http = new HttpClient { BaseAddress = new Uri("https://hub-cloud.browserstack.com/wd/hub/"), Timeout = TimeSpan.FromMinutes(4) };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{user}:{key}")));
        var phone = new RealPhone(http, tunnel);
        try
        {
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
                            ["deviceName"] = wanted[0], ["osVersion"] = wanted[1], ["realMobile"] = "true", ["local"] = "true", ["localIdentifier"] = tunnel.Name,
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
        _tunnel.Dispose();
    }
}
