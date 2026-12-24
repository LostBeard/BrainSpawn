using System.Text;
using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace BrainSpawn.Brain;

/// <summary>The client side of MCP: connects to servers when their tools are asked for, and gives each tool a name no other has.</summary>
/// <param name="programs">Whether programs can be started. A browser cannot.</param>
public sealed class McpTools(IToolServerStore store, HttpClient http, bool programs, Action<string> log) : IToolServers, IAsyncDisposable
{
    sealed record Connected(McpClient Client, List<(ToolInfo Info, string Name)> Tools);
    sealed record Connection(Task<Connected> Task, long Since);

    static readonly TimeSpan Patience = TimeSpan.FromSeconds(60); // npx downloads a program at its first start
    const long NotAgain = 90_000; // milliseconds after the start of one that failed, so that a server that is gone does not hold up every question
    readonly Dictionary<string, Connection> _connections = [];
    readonly Lock _lock = new();
    readonly SemaphoreSlim _turn = new(1);

    public bool CanStartPrograms => programs;

    public async Task<List<ToolServer>> ServersAsync() => [.. (await store.ListAsync()).Select(s => s.WithoutSecrets())];

    async Task<ToolServer?> FindAsync(string id) => (await store.ListAsync()).Find(s => s.Id == id);

    public async Task<ToolServerState> LookAsync(string id, bool again = false)
    {
        if (await FindAsync(id) is not { On: true } server) return new(id, []);
        if (again) await CloseAsync(id);
        try { return new(id, [.. (await ConnectAsync(server)).Tools.Select(t => t.Info)]); }
        catch (Exception ex) { return new(id, [], Why(server, ex)); }
    }

    public async Task<IReadOnlyList<ToolInfo>> ListAsync(IReadOnlyCollection<string>? only = null)
    {
        var wanted = (await store.ListAsync()).Where(s => s.On && (only is null || only.Any(name => name.StartsWith(s.Id + ToolServer.Mark, StringComparison.Ordinal))));
        var states = await Task.WhenAll(wanted.Select(s => LookAsync(s.Id)));
        return [.. states.SelectMany(s => s.Tools).Where(t => only is null || only.Contains(t.Name))];
    }

    /// <summary>The connection there is, or a new one.</summary>
    Task<Connected> ConnectAsync(ToolServer server)
    {
        Connection? over = null;
        try
        {
            lock (_lock)
            {
                if (_connections.TryGetValue(server.Id, out var known) && !(known.Task.IsCompletedSuccessfully ? known.Task.Result.Client.Completion.IsCompleted : known.Task.IsCompleted && Environment.TickCount64 - known.Since > NotAgain)) return known.Task;
                over = known;
                return (_connections[server.Id] = new(OpenAsync(server), Environment.TickCount64)).Task;
            }
        }
        finally { if (over is not null) _ = CloseAsync(over); }
    }

    async Task<Connected> OpenAsync(ToolServer server)
    {
        await Task.Yield(); // not while others wait for the lock
        IClientTransport transport = server.Address is { } address
            ? new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri(address), Name = server.Name, AdditionalHeaders = server.Secrets?.ToDictionary(), EnableStandaloneGetStream = false }, http, ownsHttpClient: false)
            : programs ? new StdioClientTransport(Start(server)) : throw new NotSupportedException("A browser cannot start programs. The desktop app can.");
        using var patience = new CancellationTokenSource(Patience);
        var client = await McpClient.CreateAsync(transport, new McpClientOptions { ClientInfo = new Implementation { Name = "BrainSpawn", Version = typeof(McpTools).Assembly.GetName().Version?.ToString(3) ?? "0" }, InitializationTimeout = Patience }, cancellationToken: patience.Token);
        try
        {
            var (tools, taken) = (await client.ListToolsAsync(cancellationToken: patience.Token), new HashSet<string>());
            log($"[tools] {server.Name}: {tools.Count} tools");
            return new(client, [.. tools.Select(t => (new ToolInfo(NameFor(server.Id, t.Name, taken), t.Title ?? t.Name, About(t.Description), t.JsonSchema.GetRawText(), IsRisky(server, t.ProtocolTool.Annotations), From: server.Name), t.Name))]);
        }
        catch { await client.DisposeAsync(); throw; }
    }

    StdioClientTransportOptions Start(ToolServer server)
    {
        // Not everything in this app's environment is somebody else's business: keys, for example.
        var environment = StdioClientTransportOptions.GetDefaultEnvironmentVariables();
        foreach (var (name, value) in server.Secrets ?? new Dictionary<string, string>()) environment[name] = value;
        return new() { Command = server.Program!, Arguments = [.. server.Arguments ?? []], Name = server.Name, InheritEnvironmentVariables = false, EnvironmentVariables = environment, StandardErrorLines = line => log($"[tools] {server.Name}: {line}") };
    }

    /// <summary>
    /// A server says itself what its tools do. Its word is taken only for tools that stay on this computer: harmless is what changes nothing and asks nobody else. What goes to another
    /// computer is never harmless, because the question itself tells something.
    /// </summary>
    public static bool IsRisky(ToolServer server, ToolAnnotations? says) => server.Outside || says is not { ReadOnlyHint: true, OpenWorldHint: false };

    /// <summary>Models take letters, digits, _ and -, 64 at most.</summary>
    static string NameFor(string server, string tool, HashSet<string> taken)
    {
        var name = server + ToolServer.Mark + new string([.. tool.Select(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' ? c : '_')]);
        if (name.Length > 60) name = name[..60];
        var free = name;
        for (var i = 2; !taken.Add(free); i++) free = $"{name}_{i}";
        return free;
    }

    /// <summary>Somebody else's words, on the way into what the model is told.</summary>
    static string About(string? about) => Tools.Tame(about ?? "") is { Length: > 600 } much ? much[..600] + "..." : Tools.Tame(about ?? "");

    public async Task<ToolResult> UseAsync(string name, string arguments, CancellationToken stop)
    {
        var id = name.Split(ToolServer.Mark)[0];
        if (await FindAsync(id) is not { On: true } server) return new($"There is no tool named {name}.", Failed: true);
        string? tool = null;
        Connected? connected = null;
        try
        {
            connected = await ConnectAsync(server).WaitAsync(stop);
            tool = connected.Tools.Find(t => t.Info.Name == name).Name;
            if (tool is null) return new($"There is no tool named {name}.", Failed: true);
            using var json = JsonDocument.Parse(string.IsNullOrWhiteSpace(arguments) ? "{}" : arguments);
            if (json.RootElement.ValueKind != JsonValueKind.Object) return new("The arguments have to be a JSON object.", Failed: true);
            var result = await connected.Client.CallToolAsync(new CallToolRequestParams { Name = tool, Arguments = json.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone()) }, stop);
            return new(Read(result), result.IsError == true);
        }
        catch (Exception) when (stop.IsCancellationRequested) { throw new OperationCanceledException(stop); }
        catch (JsonException) { return new("The arguments are not valid JSON.", Failed: true); }
        catch (Exception ex)
        {
            log($"[tools] {server.Name}, {tool ?? name}: {ex}");
            if (ex is not IOException || connected is null) return new(Why(server, ex), Failed: true); // not tried again: it may have been done
            Forget(server.Id, connected); // it has ended, also when its client takes a moment to notice: the next call begins anew
            return new($"{server.Name} has ended: {ex.Message}", Failed: true);
        }
    }

    static string Read(CallToolResult result)
    {
        var text = new StringBuilder();
        foreach (var part in result.Content)
            text.AppendLine(part switch
            {
                TextContentBlock t => t.Text,
                EmbeddedResourceBlock { Resource: TextResourceContents r } => r.Text,
                ResourceLinkBlock l => $"{l.Title ?? l.Name}: {l.Uri}",
                _ => $"({part.Type}: cannot be shown yet)",
            });
        if (text.Length == 0 && result.StructuredContent is { } structured) text.Append(structured.ToString());
        return text.ToString().Trim() is { Length: > 0 } some ? some : "Done.";
    }

    static string Why(ToolServer server, Exception ex) => ex switch
    {
        OperationCanceledException or TimeoutException => $"{server.Name} did not answer in time.",
        HttpRequestException { StatusCode: System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden } => $"{server.Name} wants a key, or another one.",
        HttpRequestException { StatusCode: { } code } => $"{server.Name} answered {(int)code}. The address may be wrong: many end in /mcp.",
        HttpRequestException => $"{server.Name} cannot be reached at {server.Address}." + (OperatingSystem.IsBrowser() ? " Or it does not let websites ask it: then the desktop app can still use it." : ""),
        _ when server.Program is { } program && !IsThere(program) => $"There is no program {program} on this computer. {From(program)}",
        _ when server.Program is not null => $"{server.Name} was started and did not begin to speak: {ex.Message}",
        _ => $"{server.Name}: {ex.Message}",
    };

    /// <summary>Most instructions begin with one of these two, and few say where they come from.</summary>
    static string From(string program) => Path.GetFileNameWithoutExtension(program).ToLowerInvariant() switch
    {
        "npx" or "node" or "npm" => "It comes with Node.js, from nodejs.org.",
        "uvx" or "uv" => "It comes with uv, from docs.astral.sh/uv.",
        "docker" => "It comes with Docker, from docker.com.",
        _ => "Is it installed?",
    };

    /// <summary>Whether the system would find it. Windows starts it through a shell, and then one that is missing looks like one that has ended.</summary>
    static bool IsThere(string program)
    {
        string[] ends = OperatingSystem.IsWindows() ? ["", .. (Environment.GetEnvironmentVariable("PATHEXT") ?? ".COM;.EXE;.BAT;.CMD").Split(';', StringSplitOptions.RemoveEmptyEntries)] : [""];
        var folders = program.AsSpan().IndexOfAny('/', '\\') >= 0 ? [""] : (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        return folders.Any(folder => ends.Any(end => File.Exists(Path.Combine(folder.Trim('"'), program + end))));
    }

    public async Task SaveAsync(ToolServer server)
    {
        var good = ToolServer.Checked(server) ?? throw new ArgumentException("It needs a name, and an address that begins with https:// or http://, or a program.");
        if (good.Program is not null && !programs) throw new ArgumentException("A browser cannot start programs. The desktop app can.");
        await _turn.WaitAsync();
        try
        {
            var before = await FindAsync(good.Id);
            var whole = good.WithSecretsOf(before is not null && SameTarget(before, good) ? before : null);
            if (good.Secrets?.Keys.FirstOrDefault(k => !whole.Secrets!.ContainsKey(k)) is { } empty)
                throw new ArgumentException(before?.Secrets?.ContainsKey(empty) == true ? $"Give {empty} again: it would go to somebody else now." : $"{empty} has no value.");
            await store.SaveAsync(whole);
        }
        finally { _turn.Release(); }
        await CloseAsync(good.Id);
    }

    /// <summary>A key belongs to whom it was given for. Whoever changes the address has to give it again.</summary>
    static bool SameTarget(ToolServer a, ToolServer b) => a.Program == b.Program && (a.Address, b.Address) switch
    {
        (null, null) => true,
        ({ } x, { } y) => new Uri(x).GetLeftPart(UriPartial.Authority) == new Uri(y).GetLeftPart(UriPartial.Authority),
        _ => false,
    };

    public async Task RemoveAsync(string id)
    {
        await store.DeleteAsync(id);
        await CloseAsync(id);
    }

    Task CloseAsync(string id)
    {
        Connection? closing;
        lock (_lock) _connections.Remove(id, out closing);
        return closing is null ? Task.CompletedTask : CloseAsync(closing);
    }

    void Forget(string id, Connected ended)
    {
        Connection? closing;
        lock (_lock)
        {
            if (!_connections.TryGetValue(id, out closing) || !closing.Task.IsCompletedSuccessfully || closing.Task.Result != ended) return; // there is a new one already
            _connections.Remove(id);
        }
        _ = CloseAsync(closing);
    }

    async Task CloseAsync(Connection closing)
    {
        try { await (await closing.Task).Client.DisposeAsync(); }
        catch (Exception ex) { log($"[tools] closed: {ex.Message}"); } // it never opened, or had ended by itself
    }

    public async ValueTask DisposeAsync()
    {
        string[] all;
        lock (_lock) all = [.. _connections.Keys];
        await Task.WhenAll(all.Select(CloseAsync));
    }
}
