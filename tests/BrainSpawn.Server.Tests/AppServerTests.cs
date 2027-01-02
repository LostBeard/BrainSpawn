using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using BrainSpawn.Brain;
using BrainSpawn.Server;
using SpawnDev.AI.Server;

namespace BrainSpawn.Server.Tests;

/// <summary>A real server on a real port, with a small web folder and its own data folder.</summary>
public sealed class ServerRig : IAsyncDisposable
{
    readonly string _folder = Path.Combine(Path.GetTempPath(), "brainspawn-test-" + Guid.NewGuid().ToString("N"));

    public DataFolder Data { get; }
    public AppServer Server { get; private set; } = null!;
    public Desktop Host { get; } = new();
    public List<string> Log { get; } = [];
    public ModelsHost Models { get; private set; } = null!;
    public NativeBrain Brain => Models.Brain;
    public Workshop Workshop { get; private set; } = null!;
    public School School { get; private set; } = null!;
    public string DataPath => Path.Combine(_folder, "data");
    string Web => Path.Combine(_folder, "web");

    ServerRig()
    {
        Directory.CreateDirectory(Path.Combine(Web, "_framework"));
        File.WriteAllText(Path.Combine(Web, "index.html"), "<html><head></head><body>app</body></html>");
        File.WriteAllText(Path.Combine(Web, "_framework", "a.123.wasm"), "wasm");
        Data = new DataFolder(DataPath);
    }

    /// <param name="others">The models other programs have. By default none, whatever the computer that runs the tests has.</param>
    public static async Task<ServerRig> StartAsync(string? device = null, Func<IReadOnlyList<LocalModel>>? others = null, OllamaModelSource? ollama = null)
    {
        var rig = new ServerRig();
        rig.Models = new ModelsHost(rig.Data, line => { lock (rig.Log) rig.Log.Add(line); }, device, others ?? (() => []), ollama);
        rig.Workshop = new(rig.Brain, Path.Combine(rig.DataPath, "library"), line => { lock (rig.Log) rig.Log.Add(line); });
        rig.Server = await AppServer.StartAsync(rig.Web, rig.Data, rig.Host, brain: rig.Brain, workshop: rig.Workshop, school: rig.School = rig.OpenSchool());
        await rig.School.OpenAsync();
        return rig;
    }

    /// <summary>One for the same folder, as after a new start of the app.</summary>
    public School OpenSchool() => new(Brain, Path.Combine(DataPath, "lessons"), line => { lock (Log) Log.Add(line); });

    public async Task RestartAsync()
    {
        await Server.DisposeAsync();
        Server = await AppServer.StartAsync(Web, new DataFolder(DataPath), Host);
    }

    /// <summary>A client that has opened the window's address, so it has the key.</summary>
    public async Task<HttpClient> WindowAsync()
    {
        var client = new HttpClient(new HttpClientHandler { CookieContainer = new CookieContainer() }) { BaseAddress = new Uri(Server.Address) };
        Assert.Contains("app", await client.GetStringAsync(Server.WindowAddress));
        return client;
    }

    public async ValueTask DisposeAsync()
    {
        await Server.DisposeAsync();
        await Workshop.DisposeAsync();
        await School.DisposeAsync();
        await Models.DisposeAsync();
        Directory.Delete(_folder, recursive: true);
    }

    public sealed class Desktop : IDesktopHost
    {
        public DesktopState State { get; private set; } = new("1.0.0", true, false, true, true, new("idle"), new(true, 11434, null, null, false, [], []), 0, new("C:\\models", 0, 0, null, null), true, new(null, "One", ["One", "Two"]));
        public Task ChangeAsync(DesktopChange change)
        {
            State = State with { CloseToTray = change.CloseToTray ?? State.CloseToTray, LongestChat = change.LongestChat ?? State.LongestChat };
            return Task.CompletedTask;
        }
        public string AddKey(string? name) => "bs-key-for-" + name;
        public bool RemoveKey(string start) => start == "bs-known";
        public bool LimitKey(KeyLimit limit) => limit.Start == "bs-known";
        public void CheckForUpdates() { }
        public void BrowseForModels() { }
        public void BrowseForOwn() { }
        public List<string> Coding { get; } = [];
        public void StartClaudeCode(string model, int chat) => Coding.Add($"{model} {chat}");
        public void HasClaudeCode(string? address) => State = State with { ClaudeCode = true, Api = State.Api with { Address = address } };
        public bool Restart() => false;
        public List<Uri> Opened { get; } = [];
        public void OpenLink(Uri address) => Opened.Add(address);
        public void ShowLibrary() { }
    }
}

public class AppServerTests
{
    static HttpRequestMessage Change(string? origin)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/brain/desktop") { Content = JsonContent.Create(new DesktopChange(CloseToTray: false)) };
        if (origin is not null) request.Headers.Add("Origin", origin);
        return request;
    }

    [Fact]
    public async Task The_window_reads_and_changes_the_desktop_settings()
    {
        await using var rig = await ServerRig.StartAsync();
        using var window = await rig.WindowAsync();
        Assert.True((await window.GetFromJsonAsync<DesktopState>("/brain/desktop"))!.CloseToTray);
        using var response = await window.SendAsync(Change(rig.Server.Address));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False(rig.Host.State.CloseToTray);

        async Task<HttpStatusCode> LongestAsync(int tokens)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/brain/desktop") { Content = JsonContent.Create(new DesktopChange(LongestChat: tokens)), Headers = { { "Origin", rig.Server.Address } } };
            using var answer = await window.SendAsync(request);
            return answer.StatusCode;
        }
        Assert.Equal((HttpStatusCode.OK, 8192), (await LongestAsync(8192), rig.Host.State.LongestChat));
        Assert.Equal((HttpStatusCode.OK, 262_144), (await LongestAsync(262_144), rig.Host.State.LongestChat));
        Assert.Equal((HttpStatusCode.BadRequest, 262_144), (await LongestAsync(5_000_000), rig.Host.State.LongestChat)); // no model was made for that
        Assert.Equal((HttpStatusCode.OK, 0), (await LongestAsync(0), rig.Host.State.LongestChat));
    }

    /// <summary>Whoever could make a key could let anybody in, so only the window can.</summary>
    [Fact]
    public async Task Only_the_window_makes_and_removes_keys_for_other_devices()
    {
        await using var rig = await ServerRig.StartAsync();
        using var window = await rig.WindowAsync();
        using var other = new HttpClient { BaseAddress = new Uri(rig.Server.Address) };
        async Task<HttpResponseMessage> SendAsync(HttpClient from, HttpMethod method, string path, string? origin)
        {
            using var request = new HttpRequestMessage(method, path) { Content = method == HttpMethod.Post ? JsonContent.Create(new NewKey("Phone")) : null };
            if (origin is not null) request.Headers.Add("Origin", origin);
            return await from.SendAsync(request);
        }
        foreach (var (method, path) in new[] { (HttpMethod.Post, "/brain/desktop/keys"), (HttpMethod.Delete, "/brain/desktop/keys?start=bs-known") })
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(other, method, path, rig.Server.Address)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(window, method, path, "https://example.org")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(window, method, path, null)).StatusCode);
        }
        using var made = await SendAsync(window, HttpMethod.Post, "/brain/desktop/keys", rig.Server.Address);
        Assert.Equal("bs-key-for-Phone", (await made.Content.ReadFromJsonAsync<NewKey>())!.Key);
        async Task<HttpStatusCode> LimitAsync(HttpClient from, KeyLimit limit, string? origin)
        {
            using var request = new HttpRequestMessage(HttpMethod.Put, "/brain/desktop/keys") { Content = JsonContent.Create(limit) };
            if (origin is not null) request.Headers.Add("Origin", origin);
            using var answer = await from.SendAsync(request);
            return answer.StatusCode;
        }
        Assert.Equal(HttpStatusCode.NoContent, await LimitAsync(window, new("bs-known", 1000, "week"), rig.Server.Address));
        Assert.Equal(HttpStatusCode.NoContent, await LimitAsync(window, new("bs-known", 0), rig.Server.Address));
        Assert.Equal(HttpStatusCode.NotFound, await LimitAsync(window, new("bs-other", 1000, "week"), rig.Server.Address));
        foreach (var wrong in new KeyLimit[] { new("bs-known", -1, "day"), new("bs-known", 5), new("bs-known", 5, "year"), new("bs-known", long.MaxValue, "day") })
            Assert.Equal(HttpStatusCode.BadRequest, await LimitAsync(window, wrong, rig.Server.Address));
        Assert.Equal(HttpStatusCode.Unauthorized, await LimitAsync(other, new("bs-known", 1000, "week"), rig.Server.Address));
        Assert.Equal(HttpStatusCode.Forbidden, await LimitAsync(window, new("bs-known", 1000, "week"), null));
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(window, HttpMethod.Delete, "/brain/desktop/keys?start=bs-known", rig.Server.Address)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(window, HttpMethod.Delete, "/brain/desktop/keys?start=bs-other", rig.Server.Address)).StatusCode);
    }

    [Theory]
    [InlineData("https://github.com/LostBeard/BrainSpawn", true)]
    [InlineData("http://example.org/page", true)]
    [InlineData("file:///C:/Windows/System32/calc.exe", false)]
    [InlineData("C:\\Windows\\System32\\calc.exe", false)]
    [InlineData("calc.exe", false)]
    [InlineData("ms-settings:about", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public async Task Only_websites_are_opened_outside_the_window(string? url, bool opens)
    {
        await using var rig = await ServerRig.StartAsync();
        using var window = await rig.WindowAsync();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/brain/desktop/link") { Content = JsonContent.Create(new DesktopLink(url!)) };
        request.Headers.Add("Origin", rig.Server.Address);
        using var response = await window.SendAsync(request);
        Assert.Equal(opens ? HttpStatusCode.Accepted : HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(opens ? [new Uri(url!)] : [], rig.Host.Opened);
    }

    [Fact]
    public async Task Without_the_key_nothing_is_told_or_changed()
    {
        await using var rig = await ServerRig.StartAsync();
        using var other = new HttpClient { BaseAddress = new Uri(rig.Server.Address) };
        Assert.Equal(HttpStatusCode.Unauthorized, (await other.GetAsync("/brain/desktop")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await other.GetAsync("/brain/open?key=0000")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await other.SendAsync(Change(rig.Server.Address))).StatusCode);
        Assert.True(rig.Host.State.CloseToTray);
    }

    [Theory]
    [InlineData("https://evil.example")]
    [InlineData("null")]
    [InlineData(null)]
    public async Task A_change_from_another_page_is_refused_even_with_the_key(string? origin)
    {
        await using var rig = await ServerRig.StartAsync();
        using var window = await rig.WindowAsync();
        using var response = await window.SendAsync(Change(origin));
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.True(rig.Host.State.CloseToTray);
    }

    [Fact]
    public async Task Another_name_for_this_port_is_refused()
    {
        await using var rig = await ServerRig.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(rig.Server.Address) };
        using var request = new HttpRequestMessage(HttpMethod.Get, "/") { Headers = { Host = "evil.example" } };
        Assert.Equal(HttpStatusCode.MisdirectedRequest, (await client.SendAsync(request)).StatusCode);
    }

    [Fact]
    public async Task It_listens_to_this_machine_only()
    {
        await using var rig = await ServerRig.StartAsync();
        var addresses = (await Dns.GetHostAddressesAsync(Dns.GetHostName(), AddressFamily.InterNetwork)).Where(a => !IPAddress.IsLoopback(a)).ToList();
        foreach (var address in addresses)
        {
            using var client = new TcpClient();
            await Assert.ThrowsAnyAsync<Exception>(async () => await client.ConnectAsync(address, new Uri(rig.Server.Address).Port).WaitAsync(TimeSpan.FromSeconds(4)));
        }
    }

    [Fact]
    public async Task The_page_says_it_is_the_desktop_and_updates_are_never_hidden_by_a_cache()
    {
        await using var rig = await ServerRig.StartAsync();
        using var window = await rig.WindowAsync();
        using var page = await window.GetAsync("/");
        Assert.Contains("<meta name=\"brainspawn-host\" content=\"desktop\" />", await page.Content.ReadAsStringAsync());
        Assert.True(page.Headers.CacheControl!.NoCache);
        using var file = await window.GetAsync("/_framework/a.123.wasm");
        Assert.Contains("immutable", file.Headers.CacheControl!.ToString());
        Assert.Equal("application/wasm", file.Content.Headers.ContentType!.MediaType);
    }

    [Fact]
    public async Task The_address_stays_the_same_after_a_restart_and_moves_only_when_it_is_taken()
    {
        await using var rig = await ServerRig.StartAsync();
        var first = rig.Server.Address;
        await rig.RestartAsync();
        Assert.Equal(first, rig.Server.Address);
        await rig.Server.DisposeAsync();
        var taken = new TcpListener(IPAddress.Loopback, new Uri(first).Port);
        taken.Start();
        try { await rig.RestartAsync(); Assert.NotEqual(first, rig.Server.Address); }
        finally { taken.Stop(); }
    }
}

public class DataFolderTests : IDisposable
{
    readonly string _path = Path.Combine(Path.GetTempPath(), "brainspawn-data-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void Settings_are_kept()
    {
        new DataFolder(_path).Change(s => { s.CloseToTray = false; s.AppPort = 5000; });
        var again = new DataFolder(_path).Settings;
        Assert.False(again.CloseToTray);
        Assert.Equal(5000, again.AppPort);
        Assert.True(again.AutoUpdate);
    }

    [Fact]
    public void A_damaged_file_is_set_aside_and_the_app_starts()
    {
        Directory.CreateDirectory(_path);
        File.WriteAllText(Path.Combine(_path, "settings.json"), "{ \"closeToTray\": fal");
        Assert.True(new DataFolder(_path).Settings.CloseToTray);
        Assert.Contains("fal", File.ReadAllText(Path.Combine(_path, "settings.json.damaged")));
    }

    public void Dispose() => Directory.Delete(_path, recursive: true);
}
