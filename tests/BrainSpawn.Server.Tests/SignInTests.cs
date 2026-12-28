using System.Net;
using System.Net.Http.Json;
using BrainSpawn.Brain;
using BrainSpawn.TestTools;

namespace BrainSpawn.Server.Tests;

/// <summary>Signing in to a server with tools, as the MCP specification wants it, against a real one that lets nobody else in.</summary>
public sealed class SignInTests : IAsyncLifetime
{
    static readonly Uri Home = new("http://127.0.0.1:5999/signed-in");
    readonly string _folder = Path.Combine(Path.GetTempPath(), "brainspawn-signin-" + Guid.NewGuid().ToString("N"));
    readonly WayBack _back = new() { Address = Home };
    /// <summary>The user's browser. It says where a page sends it, and does not go there.</summary>
    readonly HttpClient _browser = new(new HttpClientHandler { AllowAutoRedirect = false });
    readonly List<string> _log = [];
    McpTools _tools = null!;

    string Desk => Path.Combine(_folder, "desk.txt");
    string[] Seen => File.Exists(Desk) ? File.ReadAllLines(Desk) : [];
    string Files => Path.Combine(_folder, "tools");
    string Saved => File.ReadAllText(Directory.GetFiles(Files).Single());

    McpTools Open(WayBack? back) => new(new ToolServerFiles(Files, Log), new HttpClient { Timeout = Timeout.InfiniteTimeSpan }, programs: true, Log, back);
    void Log(string line) { lock (_log) _log.Add(line); }

    public Task InitializeAsync()
    {
        Directory.CreateDirectory(_folder);
        _tools = Open(_back);
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        await _tools.DisposeAsync();
        _browser.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    Task<ToolsRig> ServeAsync(string how = "yes", int port = 0, int lasts = 3600) => ToolsRig.ServeAsync(signIn: how, desk: Desk, port: port, lasts: lasts);

    /// <summary>What the user presses on the server's page, and where that leads.</summary>
    async Task<Uri> PressAsync(string page, string button)
    {
        var html = await _browser.GetStringAsync(page);
        var from = html.IndexOf("href=\"", html.IndexOf($"id=\"{button}\"", StringComparison.Ordinal), StringComparison.Ordinal) + 6;
        return new(WebUtility.HtmlDecode(html[from..html.IndexOf('"', from)]));
    }

    async Task<ToolServerState> SignInAsync(string id, string button = "agree")
    {
        var page = (await _tools.SignInAsync(id)).Address!;
        var home = await PressAsync(page, button);
        Assert.Equal(Home.AbsolutePath, home.AbsolutePath);
        Assert.True(_back.Arrived(home.Query));
        Assert.False(_back.Arrived(home.Query)); // once
        return await _tools.SignedInAsync(id);
    }

    async Task<string> CountAsync() => (await _tools.UseAsync("shop__count_letters", """{"word":"carrot","letter":"r"}""", default)).Text;

    [Fact]
    public async Task A_user_signs_in_once()
    {
        await using var shop = await ServeAsync();
        await _tools.SaveAsync(new("shop", "Shop", shop.Address));
        var before = await _tools.LookAsync("shop");
        Assert.Equal(("Shop needs you to sign in or enter a key.", true, 0), (before.Problem, before.SignIn, before.Tools.Count));
        Assert.Equal("Shop needs you to sign in or enter a key.", await CountAsync());
        Assert.Empty(Seen); // nothing introduces itself there before the user wants it

        var page = new Uri((await _tools.SignInAsync("shop")).Address!);
        var asked = WayBack.Read(page.Query);
        Assert.Equal((new Uri(shop.Address).Authority, "S256", Home.ToString()), (page.Authority, asked["code_challenge_method"], asked["redirect_uri"]));
        Assert.True(asked["state"].Length >= 16);
        Assert.Equal("Shop needs you to sign in or enter a key.", (await _tools.LookAsync("shop")).Problem); // a chat does not wait for the user meanwhile
        var waiting = _tools.SignedInAsync("shop");
        foreach (var wrong in new[] { "", "?code=1", "?code=1&state=" + new string('x', asked["state"].Length), "?state=" + asked["state"] }) Assert.False(_back.Arrived(wrong), wrong);
        Assert.False(waiting.IsCompleted);
        Assert.True(_back.Arrived((await PressAsync(page.AbsoluteUri, "agree")).Query));
        var state = await waiting;
        Assert.Equal((null, false, 8), (state.Problem, state.SignIn, state.Tools.Count));
        Assert.Equal("r is 2 times in carrot.", await CountAsync());

        // What it got is kept, told to nobody, and good after the app was closed.
        var shown = (await _tools.ServersAsync()).Single();
        Assert.Equal(new Pass(), shown.Pass);
        Assert.Contains("\"token\":", Saved);
        await _tools.DisposeAsync();
        _tools = Open(_back);
        Assert.Equal("r is 2 times in carrot.", await CountAsync());
        await _tools.SaveAsync(shown with { Name = "Net" }); // as the page saves it
        Assert.Equal((null, "Net"), ((await _tools.LookAsync("shop")).Problem, (await _tools.ServersAsync()).Single().Name));
        Assert.Equal([$"registered BrainSpawn for {Home}", "signed in"], Seen);

        await _tools.SignOutAsync("shop");
        Assert.DoesNotContain("\"token\":", Saved);
        Assert.True((await _tools.LookAsync("shop")).SignIn);
    }

    [Fact]
    public async Task What_it_got_is_renewed_and_goes_to_nobody_else()
    {
        var shop = await ServeAsync(lasts: 2);
        await _tools.SaveAsync(new("shop", "Shop", shop.Address));
        Assert.Null((await SignInAsync("shop")).Problem);
        for (var i = 0; i < 2; i++)
        {
            await Task.Delay(2500);
            Assert.Equal("r is 2 times in carrot.", await CountAsync());
        }
        Assert.True(Seen.Count(l => l == "refreshed") >= 2, string.Join(", ", Seen));
        Assert.DoesNotContain("refused", Seen); // each was used once
        await _tools.DisposeAsync();
        await Task.Delay(2500);
        _tools = Open(_back);
        Assert.Equal("r is 2 times in carrot.", await CountAsync()); // also by an app that was closed meanwhile
        Assert.Single(Seen, l => l.StartsWith("registered"));

        // The server has forgotten all: the user is asked again, not in the middle of a chat, and by no window that opens by itself.
        var port = new Uri(shop.Address).Port;
        await shop.DisposeAsync();
        shop = await ServeAsync(port: port);
        var first = await CountAsync(); // that the connection is gone may be all it notices
        if (!first.Contains("sign in")) first = await CountAsync();
        Assert.Equal("Shop wants you to sign in again.", first);
        var state = await _tools.LookAsync("shop", again: true);
        Assert.Equal(("Shop wants you to sign in again.", true), (state.Problem, state.SignIn));
        Assert.Null((await SignInAsync("shop")).Problem);
        Assert.Equal("r is 2 times in carrot.", await CountAsync());

        // Another address is another server.
        await _tools.SaveAsync((await _tools.ServersAsync()).Single() with { Address = "http://127.0.0.1:1/mcp" });
        Assert.DoesNotContain("\"token\":", Saved);
        await shop.DisposeAsync();
    }

    /// <summary>The connection that came about by signing in must not wait for the user again: nobody shows them a page, and the chat would stand still for ever.</summary>
    [Fact]
    public async Task A_server_that_forgets_its_users_leaves_no_call_waiting()
    {
        var shop = await ServeAsync();
        await _tools.SaveAsync(new("shop", "Shop", shop.Address));
        Assert.Null((await SignInAsync("shop")).Problem);
        Assert.Equal("r is 2 times in carrot.", await CountAsync());
        var port = new Uri(shop.Address).Port;
        await shop.DisposeAsync();
        await using var next = await ServeAsync(port: port);
        Assert.Equal("Shop wants you to sign in again.", await CountAsync().WaitAsync(TimeSpan.FromSeconds(20)));
        Assert.True((await _tools.LookAsync("shop").WaitAsync(TimeSpan.FromSeconds(20))).SignIn);
        Assert.Null((await SignInAsync("shop")).Problem);
        Assert.Equal("r is 2 times in carrot.", await CountAsync());
    }

    [Fact]
    public async Task What_goes_wrong_is_said_in_words()
    {
        await using var shop = await ServeAsync();
        await _tools.SaveAsync(new("shop", "Shop", shop.Address));
        var no = await SignInAsync("shop", "refuse");
        Assert.Equal(("127.0.0.1 reports that you didn't agree.", true), (no.Problem, no.SignIn));

        // Begun twice: the first is over. Cancelled: so is the second.
        var first = new Uri((await _tools.SignInAsync("shop")).Address!);
        var second = new Uri((await _tools.SignInAsync("shop")).Address!);
        for (var i = 0; i < 50 && _back.Arrived("?error=x&state=" + WayBack.Read(first.Query)["state"]); i++) Assert.Fail("Somebody still waits for the first.");
        var waiting = _tools.SignedInAsync("shop");
        await _tools.SignOutAsync("shop");
        Assert.Equal("You aren't signed in to Shop.", (await waiting).Problem);
        Assert.False(_back.Arrived((await PressAsync(second.AbsoluteUri, "agree")).Query));
        Assert.DoesNotContain("signed in", Seen);

        foreach (var (how, why) in new[]
        {
            ("closed", "Desk doesn't let BrainSpawn sign in. If you have a key for it, add it under \"Change\", then \"Headers\"."),
            ("none", "Desk doesn't let BrainSpawn sign in. If you have a key for it, add it under \"Change\", then \"Headers\"."),
            ("script", "Desk doesn't let BrainSpawn sign in. If you have a key for it, add it under \"Change\", then \"Headers\"."), // the library does not even ask us
        })
        {
            await using var other = await ServeAsync(how);
            await _tools.SaveAsync(new("desk", "Desk", other.Address));
            Assert.True((await _tools.LookAsync("desk", again: true)).SignIn, how);
            Assert.Equal(why, (await Assert.ThrowsAsync<ArgumentException>(() => _tools.SignInAsync("desk"))).Message);
        }

        // With a key of the user's there is no signing in, and without a way back neither.
        await _tools.SaveAsync(new("desk", "Desk", shop.Address, Secrets: new Dictionary<string, string> { ["authorization"] = "Bearer x" }));
        var state = await _tools.LookAsync("desk");
        Assert.Equal(("Desk needs a key, or a different one.", false), (state.Problem, state.SignIn));
        await Assert.ThrowsAsync<ArgumentException>(() => _tools.SignInAsync("desk"));
        await Assert.ThrowsAsync<ArgumentException>(() => _tools.SignInAsync("nobody"));
        await using var none = Open(null);
        Assert.False((await none.LookAsync("shop")).SignIn);
    }

    /// <summary>In the desktop app: the window asks, and the user's own browser comes back without any key of the app.</summary>
    [Fact]
    public async Task The_window_signs_in_through_the_users_browser()
    {
        await using var shop = await ServeAsync();
        await using var rig = await ServerRig.StartAsync("cpu");
        using var window = await rig.WindowAsync();
        async Task<HttpResponseMessage> AskAsync(HttpMethod method, string path, HttpContent? content = null)
        {
            var request = new HttpRequestMessage(method, path) { Content = content };
            request.Headers.Add("Origin", rig.Server.Address);
            return await window.SendAsync(request);
        }
        await AskAsync(HttpMethod.Put, "/brain/tools/servers", JsonContent.Create(new ToolServer("shop", "Shop", shop.Address), BrainJson.Default.ToolServer));
        var page = await (await AskAsync(HttpMethod.Post, "/brain/tools/servers/signin?id=shop")).Content.ReadFromJsonAsync(BrainJson.Default.SignInPage);
        var home = await PressAsync(page!.Address!, "agree");
        Assert.Equal(rig.Server.Address, home.GetLeftPart(UriPartial.Authority));
        var waiting = AskAsync(HttpMethod.Post, "/brain/tools/servers/signedin?id=shop");

        Assert.Contains("This sign-in has expired", await _browser.GetStringAsync(rig.Server.Address + "/signed-in?code=1&state=<script>"));
        var answer = await _browser.GetAsync(home);
        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        Assert.Contains("default-src 'none'", answer.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Contains("You can close this page", await answer.Content.ReadAsStringAsync());
        var state = await (await waiting).Content.ReadFromJsonAsync(BrainJson.Default.ToolServerState);
        Assert.Equal((null, 8), (state!.Problem, state.Tools.Count));
        var told = await window.GetStringAsync("/brain/tools/servers");
        Assert.Contains("\"pass\":{", told);
        Assert.DoesNotContain("Bearer", told);

        Assert.Equal(HttpStatusCode.Unauthorized, (await _browser.PostAsync(rig.Server.Address + "/brain/tools/servers/signin?id=shop", null)).StatusCode); // others cannot begin one
        Assert.Equal(HttpStatusCode.NoContent, (await AskAsync(HttpMethod.Post, "/brain/tools/servers/signout?id=shop")).StatusCode);
        Assert.Contains("\"pass\":null", await window.GetStringAsync("/brain/tools/servers"));
    }

    [Theory]
    [InlineData("https://example.com/in", "https://example.com/mcp", true)]
    [InlineData("https://example.com/in", "http://192.168.1.5/mcp", true)]
    [InlineData("http://192.168.1.5/in", "http://192.168.1.5/mcp", true)] // in one's own network
    [InlineData("http://example.com/in", "https://example.com/mcp", false)]
    [InlineData("javascript:alert(1)//", "http://192.168.1.5/mcp", false)]
    [InlineData("file:///C:/Windows/System32/calc.exe", "http://192.168.1.5/mcp", false)]
    [InlineData("ms-settings:", "https://example.com/mcp", false)]
    public void Only_a_website_can_be_where_the_user_signs_in(string page, string server, bool safe) => Assert.Equal(safe, McpTools.IsSafe(new(page), new(server)));

    [Theory]
    [InlineData("?code=a%2Bb&state=c+d&code=other", "a+b", "c d")]
    [InlineData("code=&state=x", "", "x")]
    public void An_answer_is_read_as_browsers_write_it(string query, string code, string state)
    {
        var said = WayBack.Read(query);
        Assert.Equal((code, state, true), (said["code"], said["state"], WayBack.IsAnswer(said)));
    }
}
