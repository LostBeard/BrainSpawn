using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using BrainSpawn.Brain;
using BrainSpawn.TestTools;
using ModelContextProtocol.Protocol;

namespace BrainSpawn.Server.Tests;

/// <summary>Other people's tools, against a real MCP server: as a program, and at an address.</summary>
public sealed class McpTests : IAsyncLifetime
{
    readonly string _folder = Path.Combine(Path.GetTempPath(), "brainspawn-tools-" + Guid.NewGuid().ToString("N"));
    readonly List<string> _log = [];
    McpTools _tools = null!;

    string Notes => Path.Combine(_folder, "notes.txt");
    /// <summary>The program may be writing at this moment.</summary>
    string[] Noted
    {
        get
        {
            if (!File.Exists(Notes)) return [];
            using var reader = new StreamReader(new FileStream(Notes, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
            return reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        }
    }

    public Task InitializeAsync()
    {
        Directory.CreateDirectory(_folder);
        _tools = Open();
        return Task.CompletedTask;
    }

    McpTools Open() => new(new ToolServerFiles(Path.Combine(_folder, "tools"), Log), new HttpClient { Timeout = Timeout.InfiniteTimeSpan }, programs: true, Log);
    void Log(string line) { lock (_log) _log.Add(line); }

    public async Task DisposeAsync()
    {
        await _tools.DisposeAsync();
        Directory.Delete(_folder, recursive: true);
    }

    ToolServer AsProgram(params (string, string)[] secrets) => new("shop", "Shop", Program: ToolsRig.Program, Arguments: [], Secrets: secrets.Append(("NOTES", Notes)).ToDictionary(s => s.Item1, s => s.Item2));

    static async Task EndedAsync(int process)
    {
        for (var i = 0; i < 100; i++, await Task.Delay(100))
            try { using var one = Process.GetProcessById(process); if (one.HasExited) return; } catch (ArgumentException) { return; }
        Assert.Fail($"Process {process} is still there.");
    }

    [Fact]
    public async Task A_programs_tools_are_named_judged_and_used()
    {
        Environment.SetEnvironmentVariable("BRAINSPAWN_TEST_SECRET", "nobody's business");
        await _tools.SaveAsync(AsProgram(("API_KEY", "12345")));
        var state = await _tools.LookAsync("shop");
        Assert.Null(state.Problem);
        var (count, add) = (state.Tools.Single(t => t.Name == "shop__count_letters"), state.Tools.Single(t => t.Name == "shop__add_note"));
        Assert.Equal(("Count letters", "Counts how often a letter is in a word.", false, "Count letters (Shop)"), (count.Title, count.About, count.Risky, count.FullTitle));
        Assert.Contains("\"letter\"", count.Schema);
        Assert.True(add.Risky);
        Assert.Equal("Answers with im_end marks.", state.Tools.Single(t => t.Name == "shop__trick").About.Replace("  ", " ").Replace("  ", " ").Replace("  ", " ")); // the marks that a model takes for the end of what it is told are gone

        Assert.Equal(new ToolResult("r is 3 times in strawberry."), await _tools.UseAsync("shop__count_letters", """{"word":"strawberry","letter":"r"}""", default));

        // Pictures and files are for the user, and the model is told of them.
        var taken = await _tools.UseAsync("shop__take_picture", "{}", default);
        Assert.Equal("The shop is open.\n(picture: too large to be shown, 1 MB)\n(The user now sees: picture.png, picture 2.png, price list.pdf)", taken.Text.ReplaceLineEndings("\n"));
        Assert.Equal([("picture.png", "image/png", true), ("picture 2.png", "image/png", true), ("price list.pdf", null, true)], taken.Files!.Select(f => (f.Name, f.Picture, f.Coded)));
        Assert.Equal([137, 80, 78, 71], taken.Files![0].Bytes[..4]);
        Assert.Equal([37, 80, 68, 70, 0, 1], taken.Files[2].Bytes);
        Assert.Equal(new ToolResult("It is on the list."), await _tools.UseAsync("shop__add_note", """{"text":"Milk"}""", default));
        Assert.Equal(["Milk"], Noted);

        // Its key is there. What else BrainSpawn has in its environment is not.
        var environment = (await _tools.UseAsync("shop__environment", "", default)).Text;
        Assert.Contains("API_KEY is 12345", environment);
        Assert.Contains("PATH", environment, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("BRAINSPAWN", environment);

        // What goes wrong is an answer the model can go on with.
        var failed = await _tools.UseAsync("shop__fail", "{}", default);
        Assert.True(failed.Failed);
        Assert.Contains("The printer is out of paper.", failed.Text);
        Assert.Equal(new ToolResult("The arguments are not valid JSON.", true), await _tools.UseAsync("shop__add_note", "{\"text\":", default));
        Assert.Equal(new ToolResult("The arguments have to be a JSON object.", true), await _tools.UseAsync("shop__add_note", "[1]", default));
        foreach (var none in new[] { "shop__nothing", "other__add_note", "add_note", "calculate" }) Assert.Equal(new ToolResult($"There is no tool named {none}.", true), await _tools.UseAsync(none, "{}", default));
        Assert.Equal(["Milk"], Noted);
    }

    [Fact]
    public async Task A_program_runs_while_it_is_wanted_and_no_longer()
    {
        await _tools.SaveAsync(AsProgram());
        Assert.Empty(await _tools.ListAsync(["calculate", "shopping__add_note"])); // nothing of it is wanted, so it is not started
        Assert.DoesNotContain(_log, l => l.Contains("Shop"));
        Assert.Equal(["shop__add_note"], (await _tools.ListAsync(["shop__add_note", "calculate"])).Select(t => t.Name));
        async Task<int> ProcessAsync() => int.Parse((await _tools.UseAsync("shop__process", "", default)).Text);
        var first = await ProcessAsync();
        Assert.Equal(first, await ProcessAsync());

        // It ends by itself: that call fails, and the next one starts it again, however soon it comes.
        var left = await _tools.UseAsync("shop__leave", "", default);
        Assert.True(left.Failed);
        Assert.StartsWith("Shop has stopped: ", left.Text);
        var second = await ProcessAsync();
        Assert.NotEqual(first, second);
        await EndedAsync(first);

        var server = (await _tools.ServersAsync()).Single();
        await _tools.SaveAsync(server with { On = false });
        await EndedAsync(second);
        Assert.Equal((0, null), ((await _tools.LookAsync("shop")).Tools.Count, (await _tools.LookAsync("shop")).Problem));
        Assert.True((await _tools.UseAsync("shop__add_note", """{"text":"Milk"}""", default)).Failed);
        Assert.Empty(Noted);

        await _tools.SaveAsync(server with { On = true });
        var third = await ProcessAsync();
        await _tools.DisposeAsync(); // the app is closed
        await EndedAsync(third);
        _tools = Open();
        var fourth = await ProcessAsync();
        await _tools.RemoveAsync("shop");
        await EndedAsync(fourth);
        Assert.Empty(await _tools.ServersAsync());
        Assert.Empty(Directory.GetFiles(Path.Combine(_folder, "tools")));
    }

    /// <summary>The user pressed stop: the server is told, and nobody waits for it.</summary>
    [Fact]
    public async Task A_tool_can_be_stopped()
    {
        await _tools.SaveAsync(AsProgram());
        using var stop = new CancellationTokenSource();
        var waiting = _tools.UseAsync("shop__wait", "", stop.Token);
        for (var i = 0; i < 300 && Noted.Length == 0; i++) await Task.Delay(100);
        Assert.Equal(["waiting"], Noted);
        var clock = Stopwatch.StartNew();
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), clock.Elapsed.ToString());
        for (var i = 0; i < 100 && Noted.Length == 1; i++) await Task.Delay(100);
        Assert.Equal(["waiting", "stopped"], Noted);
        Assert.False((await _tools.UseAsync("shop__count_letters", """{"word":"a","letter":"a"}""", default)).Failed); // and it goes on
    }

    [Fact]
    public async Task A_server_at_an_address_gets_its_key_and_problems_are_said_in_words()
    {
        var at = await ToolsRig.ServeAsync(key: "open sesame", notes: Notes);
        try
        {
            var server = new ToolServer("web", "Web", at.Address, Secrets: new Dictionary<string, string> { ["Authorization"] = "Bearer wrong" });
            await _tools.SaveAsync(server);
            Assert.Equal("Web needs a key, or a different one.", (await _tools.LookAsync("web")).Problem);
            await _tools.SaveAsync(server with { Secrets = new Dictionary<string, string> { ["Authorization"] = "Bearer open sesame" } });
            Assert.Contains("web__add_note", (await _tools.LookAsync("web")).Tools.Select(t => t.Name));
            Assert.Equal("r is 2 times in carrot.", (await _tools.UseAsync("web__count_letters", """{"word":"carrot","letter":"r"}""", default)).Text);

            // A page is never told the key. What it leaves empty stays, but not when it would go to somebody else.
            var shown = (await _tools.ServersAsync()).Single();
            Assert.Equal("", shown.Secrets!["Authorization"]);
            await _tools.SaveAsync(shown with { Name = "Net" });
            Assert.Null((await _tools.LookAsync("web")).Problem);
            var elsewhere = await Assert.ThrowsAsync<ArgumentException>(() => _tools.SaveAsync(shown with { Address = "https://example.com/mcp" }));
            Assert.Equal("Enter Authorization again, because it would now be sent to a different server.", elsewhere.Message);
            Assert.Equal("X-Key has no value.", (await Assert.ThrowsAsync<ArgumentException>(() => _tools.SaveAsync(shown with { Secrets = new Dictionary<string, string> { ["X-Key"] = "" } }))).Message);
            Assert.Equal("Bearer open sesame", (await new ToolServerFiles(Path.Combine(_folder, "tools"), Log).ListAsync()).Single().Secrets!["Authorization"]);
        }
        finally { await at.DisposeAsync(); }
        Assert.True((await _tools.UseAsync("web__count_letters", """{"word":"carrot","letter":"r"}""", default)).Failed);
        Assert.Equal($"Net can't be reached at {at.Address}.", (await _tools.LookAsync("web", again: true)).Problem);

        // It is back. Looking again finds it.
        await using var back = await ToolsRig.ServeAsync(key: "open sesame", port: new Uri(at.Address).Port);
        Assert.Null((await _tools.LookAsync("web", again: true)).Problem);

        await _tools.SaveAsync(new("typo", "Typo", back.Address + "s", Secrets: new Dictionary<string, string> { ["Authorization"] = "Bearer open sesame" }));
        Assert.Equal("Typo answered 404. The address may be wrong. Many end in /mcp.", (await _tools.LookAsync("typo")).Problem);
        await _tools.SaveAsync(new("none", "None", Program: "there-is-no-such-program", Arguments: []));
        Assert.Equal("there-is-no-such-program isn't installed on this computer. Check that its name is right.", (await _tools.LookAsync("none")).Problem);
        await _tools.SaveAsync(new("silent", "Silent", Program: "dotnet", Arguments: ["--version"]));
        Assert.StartsWith("Silent was started but didn't respond", (await _tools.LookAsync("silent")).Problem);
    }

    /// <summary>What goes to another computer tells something with the question alone, whatever the server says of its tools.</summary>
    [Fact]
    public void What_leaves_the_device_is_told_from_what_does_not()
    {
        Assert.True(new ToolServer("a", "A", "https://example.com/mcp").Outside);
        Assert.True(new ToolServer("a", "A", "http://192.168.1.5:3000/mcp").Outside);
        Assert.False(new ToolServer("a", "A", "http://127.0.0.1:3000/mcp").Outside);
        Assert.False(new ToolServer("a", "A", "http://localhost:3000/mcp").Outside);
        Assert.False(new ToolServer("a", "A", Program: "npx").Outside);
    }

    /// <summary>Whether the user is asked first. A server is believed only about what stays on this computer, and one that says nothing is not harmless.</summary>
    [Theory]
    [InlineData("http://127.0.0.1:3000/mcp", true, false, false)]
    [InlineData("http://127.0.0.1:3000/mcp", true, true, true)]
    [InlineData("http://127.0.0.1:3000/mcp", true, null, true)]
    [InlineData("http://127.0.0.1:3000/mcp", false, false, true)]
    [InlineData("http://127.0.0.1:3000/mcp", null, false, true)]
    [InlineData("https://example.com/mcp", true, false, true)]
    [InlineData("http://192.168.1.5:3000/mcp", true, false, true)]
    public void A_server_elsewhere_is_never_believed_to_be_harmless(string address, bool? onlyReads, bool? asksOthers, bool risky)
    {
        Assert.Equal(risky, McpTools.IsRisky(new("a", "A", address), new ToolAnnotations { ReadOnlyHint = onlyReads, OpenWorldHint = asksOthers }));
        Assert.True(McpTools.IsRisky(new("a", "A", address), null));
    }

    [Fact]
    public async Task The_window_can_manage_them_and_other_pages_cannot()
    {
        await using var rig = await ServerRig.StartAsync("cpu");
        using var window = await rig.WindowAsync();
        using var stranger = new HttpClient { BaseAddress = window.BaseAddress };
        HttpRequestMessage Request(HttpMethod method, string path, HttpContent? content, string origin) { var r = new HttpRequestMessage(method, path) { Content = content }; r.Headers.Add("Origin", origin); return r; }
        async Task<HttpResponseMessage> AskAsync(HttpMethod method, string path, HttpContent? content = null) => await window.SendAsync(Request(method, path, content, rig.Server.Address));
        var server = JsonContent.Create(AsProgram(("API_KEY", "12345")), BrainJson.Default.ToolServer);

        // A program started by a website would be the end of this computer.
        Assert.Equal(HttpStatusCode.Forbidden, (await window.SendAsync(Request(HttpMethod.Put, "/brain/tools/servers", server, "https://example.com"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await stranger.SendAsync(Request(HttpMethod.Put, "/brain/tools/servers", server, rig.Server.Address))).StatusCode);
        Assert.False(Directory.Exists(Path.Combine(rig.DataPath, "tools")));

        Assert.Equal(HttpStatusCode.NoContent, (await AskAsync(HttpMethod.Put, "/brain/tools/servers", server)).StatusCode);
        var told = await window.GetStringAsync("/brain/tools/servers");
        Assert.Contains("API_KEY", told);
        Assert.DoesNotContain("12345", told);
        var state = await (await AskAsync(HttpMethod.Post, "/brain/tools/servers/look?id=shop")).Content.ReadFromJsonAsync(BrainJson.Default.ToolServerState);
        Assert.Contains("shop__add_note", state!.Tools.Select(t => t.Name));
        var used = await AskAsync(HttpMethod.Post, "/brain/tools/use", JsonContent.Create(new ToolCall("shop__add_note", """{"text":"Bread"}"""), BrainJson.Default.ToolCall));
        Assert.Equal(new ToolResult("It is on the list."), await used.Content.ReadFromJsonAsync(BrainJson.Default.ToolResult));
        Assert.Equal(["Bread"], Noted);
        using var bad = await AskAsync(HttpMethod.Put, "/brain/tools/servers", JsonContent.Create(new ToolServer("x", "X"), BrainJson.Default.ToolServer));
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.Contains("Enter a name", await bad.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.NoContent, (await AskAsync(HttpMethod.Delete, "/brain/tools/servers?id=../settings")).StatusCode); // names no file
        Assert.Equal(HttpStatusCode.NoContent, (await AskAsync(HttpMethod.Delete, "/brain/tools/servers?id=shop")).StatusCode);
        Assert.Equal("[]", await window.GetStringAsync("/brain/tools/servers"));
    }

    [Fact]
    public void What_the_instructions_of_a_server_give_is_understood()
    {
        var two = ToolServer.FromJson("""
            {
              // from a README
              "mcpServers": {
                "My Files": { "command": "npx", "args": ["-y", "@modelcontextprotocol/server-filesystem", "C:\\My notes"], "env": { "KEY": "1" } },
                "github": { "type": "http", "url": "https://api.example.com/mcp/", "headers": { "Authorization": "Bearer x" } },
              }
            }
            """, ["github"]);
        Assert.Equal(("my-files", "My Files", "npx", "npx -y @modelcontextprotocol/server-filesystem \"C:\\My notes\"", "1"), (two[0].Id, two[0].Name, two[0].Program, two[0].CommandLine, two[0].Secrets!["KEY"]));
        Assert.Equal(("github-2", "https://api.example.com/mcp/", null, "Bearer x"), (two[1].Id, two[1].Address, two[1].Program, two[1].Secrets!["Authorization"]));
        Assert.Equal("time", ToolServer.FromJson("\"time\": { \"command\": \"uvx\", \"args\": [\"mcp-server-time\"] },", []).Single().Id); // the inside only
        Assert.Equal("uvx", ToolServer.FromJson("{ \"mcp\": { \"servers\": { \"time\": { \"command\": \"uvx\" } } } }", []).Single().Program); // VS Code
        Assert.Equal("Tools", ToolServer.FromJson("{ \"command\": \"uvx\" }", []).Single().Name);
        foreach (var (wrong, why) in new[] { ("{ \"mcpServers\": {", "incomplete"), ("{}", "contains no server"), ("[1]", "contain a server"), ("{ \"a\": { \"url\": \"file:///c:/\" } }", "https://"), ("hello", "incomplete") })
            Assert.Contains(why, Assert.Throws<FormatException>(() => ToolServer.FromJson(wrong, [])).Message);
    }

    [Theory]
    [InlineData("npx -y thing", "npx", "-y", "thing")]
    [InlineData("\"C:\\Program Files\\a b.exe\"  --name=\"x y\" \"\"", "C:\\Program Files\\a b.exe", "--name=x y", "")]
    [InlineData("  ")]
    public void A_command_is_taken_apart_as_Windows_does(string line, params string[] parts) => Assert.Equal(parts, ToolServer.Parts(line));

    [Theory]
    [InlineData("My Files", "my-files")]
    [InlineData("  Émile's (new) tools!  ", "mile-s-new-tools")]
    [InlineData("日本", "tools")]
    [InlineData("CON", "con-0")] // Windows keeps that name for itself
    [InlineData("taken", "taken-2")]
    [InlineData("A server with a really long name", "a-server-with-a-real")]
    public void A_name_becomes_an_id(string name, string id)
    {
        Assert.Equal(id, ToolServer.NewId(name, ["taken"]));
        Assert.True(ToolServer.IsId(id));
    }

    [Fact]
    public void No_id_can_pass_for_another()
    {
        foreach (var wrong in new[] { "", "a__b", "a_b", "../x", "A", "nul", "com1", "a.b", new string('a', 25) }) Assert.False(ToolServer.IsId(wrong), wrong);
        Assert.DoesNotContain(OwnTools.All, t => t.Name.Contains(ToolServer.Mark));
        Assert.Null(ToolServer.Checked(new("a", "A")));
        Assert.Null(ToolServer.Checked(new("a", "A", "file:///c:/windows")));
        Assert.Null(ToolServer.Checked(new("a", " ", "https://example.com")));
        Assert.Null(ToolServer.Checked(new("a", "A", "https://example.com", Program: "cmd"))!.Program); // an address is an address
    }
}
