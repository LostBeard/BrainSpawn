using System.Text;
using System.Text.Json;
using ModelContextProtocol.Authentication;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace BrainSpawn.Brain;

/// <summary>The client side of MCP: connects to servers when their tools are asked for, and gives each tool a name no other has.</summary>
/// <param name="programs">Whether programs can be started. A browser cannot.</param>
/// <param name="back">Where users come back to after they have signed in somewhere. Null: they cannot.</param>
public sealed class McpTools(IToolServerStore store, HttpClient http, bool programs, Action<string> log, WayBack? back = null) : IToolServers, IAsyncDisposable
{
    sealed record Connected(McpClient Client, List<(ToolInfo Info, string Name)> Tools);
    sealed record Connection(Task<Connected> Task, long Since);

    /// <param name="Done">When the user has signed in, and its tools are here.</param>
    sealed record SigningIn(Task Done, CancellationTokenSource Stop);

    static readonly TimeSpan Patience = TimeSpan.FromSeconds(60); // npx downloads a program at its first start
    static readonly TimeSpan ForUsers = TimeSpan.FromMinutes(10); // they may have to look for a password, or make an account
    const long NotAgain = 90_000; // milliseconds after the start of one that failed, so that a server that is gone does not hold up every question
    readonly Dictionary<string, Connection> _connections = [];
    readonly Dictionary<string, SigningIn> _signingIn = []; // apart from the connections: a chat does not wait for it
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
        catch (Exception ex) { return new(id, [], Why(server, ex), WantsSignIn(server, ex)); }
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

    /// <param name="ask">Sends the user to the page where they sign in, and brings back what it says. Null: nobody is asked now.</param>
    async Task<Connected> OpenAsync(ToolServer server, Func<AuthorizationCallbackContext, CancellationToken, Task<AuthorizationResult?>>? ask = null, CancellationToken stop = default)
    {
        await Task.Yield(); // not while others wait for the lock
        var longest = ask is null ? Patience : ForUsers;
        IClientTransport transport = server.Address is { } address
            ? new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri(address), Name = server.Name, AdditionalHeaders = server.Secrets?.ToDictionary(), EnableStandaloneGetStream = false, OAuth = Passes(server, ask) }, http, ownsHttpClient: false)
            : programs ? new StdioClientTransport(Start(server)) : throw new NotSupportedException("Browsers can't start programs. Use the desktop app for this.");
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(stop);
        patience.CancelAfter(longest);
        // The output of a program is read by two threads of the pool, one for its answers and one for its errors, and they do nothing else while it runs (measured on 2026-12-29).
        var held = server.Address is null ? HeldThreads.MakeUpFor(2) : null;
        McpClient client;
        try { client = await ConnectAsync(); }
        catch { held?.Dispose(); throw; }
        if (held is not null) _ = client.Completion.ContinueWith(_ => held.Dispose(), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);

        Task<McpClient> ConnectAsync() => McpClient.CreateAsync(transport, new McpClientOptions { ClientInfo = new Implementation { Name = "BrainSpawn", Version = typeof(McpTools).Assembly.GetName().Version?.ToString(3) ?? "0" }, InitializationTimeout = longest }, cancellationToken: patience.Token);
        try
        {
            var (tools, taken) = (await client.ListToolsAsync(cancellationToken: patience.Token), new HashSet<string>());
            log($"[tools] {server.Name}: {tools.Count} tools");
            return new(client, [.. tools.Select(t => (new ToolInfo(NameFor(server.Id, t.Name, taken), t.Title ?? t.Name, About(t.Description), t.JsonSchema.GetRawText(), IsRisky(server, t.ProtocolTool.Annotations), From: server.Name), t.Name))]);
        }
        catch { await client.DisposeAsync(); throw; }
    }

    /// <summary>Null: it is asked without. The client would introduce itself to every server that says no, before anybody wants to sign in there.</summary>
    ClientOAuthOptions? Passes(ToolServer server, Func<AuthorizationCallbackContext, CancellationToken, Task<AuthorizationResult?>>? ask) =>
        back?.Address is not { } address || server.HasKey || ask is null && server.Pass is null ? null : new()
        {
            RedirectUri = address,
            TokenCache = new PassOf(this, server, had: ask is null),
            DynamicClientRegistration = new() { ClientName = "BrainSpawn", ClientUri = new Uri("https://github.com/LostBeard/BrainSpawn") },
            AuthorizationCallbackHandler = ask ?? ((_, _) => throw Again(server)),
        };

    static SignInException Again(ToolServer server) => new($"{server.Name} wants you to sign in again.");

    /// <summary>Another tab may have got the next one meanwhile, and one that was used already is worth nothing. So it is read each time.</summary>
    sealed class PassOf(McpTools tools, ToolServer server, bool had) : ITokenCache
    {
        bool _had = had;

        public async ValueTask<TokenContainer?> GetTokensAsync(CancellationToken stop) => _had && (await tools.FindAsync(server.Id))?.Pass is { Token: { } token } pass ? new()
        {
            AccessToken = token, TokenType = pass.Type ?? "Bearer", RefreshToken = pass.Refresh, ExpiresIn = pass.Lasts, ObtainedAt = pass.Since, Scope = pass.Scope,
            ClientId = pass.Client, ClientSecret = pass.ClientSecret, TokenEndpointAuthMethod = pass.ClientMethod, AuthorizationServer = pass.Issuer,
        } : null;

        public async ValueTask StoreTokensAsync(TokenContainer tokens, CancellationToken stop)
        {
            await tools.KeepAsync(server, _had, new(tokens.AccessToken, tokens.TokenType, tokens.RefreshToken, tokens.ExpiresIn, tokens.ObtainedAt, tokens.Scope,
                tokens.ClientId, tokens.ClientSecret, tokens.TokenEndpointAuthMethod, tokens.AuthorizationServer));
            _had = true;
        }
    }

    /// <param name="had">It is the next one. Then there has to be one: the user may have signed out.</param>
    async Task KeepAsync(ToolServer server, bool had, Pass pass)
    {
        await _turn.WaitAsync();
        try { if (await FindAsync(server.Id) is { } now && SameTarget(now, server) && !(had && now.Pass is null)) await store.SaveAsync(now with { Pass = pass }); }
        finally { _turn.Release(); }
    }

    public async Task<SignInPage> SignInAsync(string id)
    {
        if (await FindAsync(id) is not { On: true, Address: not null } server) throw new ArgumentException("This server doesn't need you to sign in.");
        if (back?.Address is null || server.HasKey) throw new ArgumentException($"{server.Name} already uses the key in its headers. Remove the key if you want to sign in instead.");
        var (page, stop) = (new TaskCompletionSource<Uri>(TaskCreationOptions.RunContinuationsAsynchronously), new CancellationTokenSource(ForUsers));
        SigningIn? before;
        SigningIn now;
        lock (_lock)
        {
            _signingIn.Remove(id, out before);
            _signingIn[id] = now = new(SignInAsync(server, page, stop.Token), stop);
        }
        before?.Stop.Cancel();
        if (await Task.WhenAny(page.Task, now.Done) == page.Task) return new((await page.Task).AbsoluteUri);
        try { await now.Done; }
        catch (Exception ex)
        {
            log($"[tools] {server.Name}, signing in: {ex}");
            throw new ArgumentException(WhyNot(server, ex));
        }
        return new((string?)null);
    }

    async Task SignInAsync(ToolServer server, TaskCompletionSource<Uri> page, CancellationToken stop)
    {
        var connected = await OpenAsync(server, (asked, over) => AskAsync(server, asked, page, over), stop);
        Connection? over = null;
        lock (_lock)
        {
            if (!stop.IsCancellationRequested)
            {
                _connections.Remove(server.Id, out over);
                _connections[server.Id] = new(Task.FromResult(connected), Environment.TickCount64);
                connected = null;
            }
        }
        if (over is not null) await CloseAsync(over);
        if (connected is null) return;
        await connected.Client.DisposeAsync();
        stop.ThrowIfCancellationRequested();
    }

    /// <summary>The server says where the user signs in. It becomes a link that they press, so it has to be a website, and no less private than the server itself.</summary>
    public static bool IsSafe(Uri page, Uri server) => page.Scheme == Uri.UriSchemeHttps || page.Scheme == Uri.UriSchemeHttp && server.Scheme == Uri.UriSchemeHttp;

    async Task<AuthorizationResult?> AskAsync(ToolServer server, AuthorizationCallbackContext asked, TaskCompletionSource<Uri> page, CancellationToken stop)
    {
        var to = asked.AuthorizationUri;
        if (page.Task.IsCompleted) throw Again(server); // the connection lives on after the sign-in and may be refused one day. Nobody shows the user a page then
        if (!IsSafe(to, new Uri(server.Address!))) throw new SignInException($"{server.Name} uses a sign-in page that isn't safe to open.");
        var answer = back!.WaitAsync(WayBack.Read(to.Query).GetValueOrDefault("state") ?? throw new SignInException($"{server.Name} doesn't offer a safe way to sign in."), stop);
        page.TrySetResult(to);
        var said = await answer;
        if (said.GetValueOrDefault("error") is { } error)
            throw new SignInException(error == "access_denied" ? $"{to.IdnHost} reports that you didn't agree." : $"{to.IdnHost} says: {About(said.GetValueOrDefault("error_description") ?? error)}");
        return new AuthorizationResult { Code = said["code"], State = said["state"], Iss = said.GetValueOrDefault("iss") };
    }

    public async Task<ToolServerState> SignedInAsync(string id, CancellationToken stop = default)
    {
        SigningIn? waiting;
        lock (_lock) _signingIn.TryGetValue(id, out waiting);
        if (waiting is null || await FindAsync(id) is not { } server) return await LookAsync(id);
        try { await waiting.Done.WaitAsync(stop); }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { throw; } // the page is gone, the user may still come back
        catch (Exception ex)
        {
            log($"[tools] {server.Name}, signing in: {ex}");
            return new(id, [], WhyNot(server, ex), SignIn: true);
        }
        finally { if (waiting.Done.IsCompleted) lock (_lock) if (_signingIn.GetValueOrDefault(id) == waiting) _signingIn.Remove(id); }
        return await LookAsync(id);
    }

    public async Task SignOutAsync(string id)
    {
        await _turn.WaitAsync();
        try { if (await FindAsync(id) is { Pass: not null } server) await store.SaveAsync(server with { Pass = null }); }
        finally { _turn.Release(); }
        await CloseAsync(id);
    }

    static T? Inside<T>(Exception? ex) where T : Exception
    {
        for (; ex is not null; ex = ex.InnerException) if (ex is T it) return it;
        return null;
    }

    static bool IsNo(Exception ex) => Inside<HttpRequestException>(ex) is { StatusCode: System.Net.HttpStatusCode.Unauthorized };

    bool WantsSignIn(ToolServer server, Exception ex) => back?.Address is not null && server is { Address: not null, HasKey: false } && (Inside<SignInException>(ex) is not null || IsNo(ex));

    /// <summary>Why signing in did not work.</summary>
    static string WhyNot(ToolServer server, Exception ex) => Inside<SignInException>(ex)?.Message ?? ex switch
    {
        OperationCanceledException or TimeoutException => $"You aren't signed in to {server.Name}.",
        _ when Inside<HttpRequestException>(ex) is { StatusCode: null } => Why(server, Inside<HttpRequestException>(ex)!),
        _ => $"{server.Name} doesn't let BrainSpawn sign in. If you have a key for it, add it under \"Edit\", then \"Headers\".",
    };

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
            var (text, files) = Read(result);
            return new(text, result.IsError == true, Files: files.Count > 0 ? files : null);
        }
        catch (Exception) when (stop.IsCancellationRequested) { throw new OperationCanceledException(stop); }
        catch (JsonException) { return new("The arguments are not valid JSON.", Failed: true); }
        catch (Exception ex)
        {
            log($"[tools] {server.Name}, {tool ?? name}: {ex}");
            if (connected is not null && WantsSignIn(server, ex)) Forget(server.Id, connected); // or its tools would look as if they were here
            if (ex is not IOException || connected is null) return new(Why(server, ex), Failed: true); // not tried again: it may have been done
            Forget(server.Id, connected); // it has ended, also when its client takes a moment to notice: the next call begins anew
            return new($"{server.Name} has stopped: {ex.Message}", Failed: true);
        }
    }

    /// <summary>A picture of a whole page is larger than what a program draws, and it stays with the answer all the same. Together no more than a program may make.</summary>
    const int LongestFile = 1_200_000, LongestInAll = MadeFile.Most * MadeFile.Longest;

    /// <summary>What the model is told, and what the user gets to see: pictures, and other files to save.</summary>
    static (string Text, List<MadeFile> Files) Read(CallToolResult result)
    {
        var (text, files, all) = (new StringBuilder(), new List<MadeFile>(), 0);
        foreach (var part in result.Content)
            switch (part)
            {
                case TextContentBlock t: text.AppendLine(t.Text); break;
                case EmbeddedResourceBlock { Resource: TextResourceContents r }: text.AppendLine(r.Text); break;
                case ResourceLinkBlock l: text.AppendLine($"{l.Title ?? l.Name}: {l.Uri}"); break;
                case ImageContentBlock p: Take("picture", p.MimeType, () => p.DecodedData); break;
                case AudioContentBlock s: Take("sound", s.MimeType, () => s.DecodedData); break;
                case EmbeddedResourceBlock { Resource: BlobResourceContents b }: Take(NameIn(b.Uri), b.MimeType, () => b.DecodedData); break;
                default: text.AppendLine($"({part.Type}: can't be shown yet)"); break;
            }
        if (files.Count > 0) text.AppendLine($"(The user now sees: {string.Join(", ", files.Select(f => f.Name))})");
        if (text.Length == 0 && result.StructuredContent is { } structured) text.Append(structured.ToString());
        return (text.ToString().Trim() is { Length: > 0 } some ? some : "Done.", files);

        void Take(string name, string? kind, Func<ReadOnlyMemory<byte>> read)
        {
            ReadOnlyMemory<byte> bytes;
            try { bytes = read(); }
            catch (FormatException) { text.AppendLine($"({name}: it is damaged)"); return; }
            if (bytes.Length > LongestFile || all + bytes.Length > LongestInAll || files.Count == MadeFile.Most) { text.AppendLine($"({name}: too large to be shown, {ModelInfo.InWords(bytes.Length)})"); return; }
            all += bytes.Length;
            if (Path.GetExtension(name).Length == 0) name += EndingOf(kind);
            var (free, end) = (name, Path.GetExtension(name));
            for (var i = 2; files.Exists(f => f.Name == free); i++) free = $"{name[..^end.Length]} {i}{end}";
            files.Add(MadeFile.Of(free, bytes.Span));
        }
    }

    /// <summary>The last part of an address, as a name for a file.</summary>
    static string NameIn(string? address)
    {
        var name = Uri.UnescapeDataString((address ?? "").Split('?', '#')[0].TrimEnd('/'));
        name = new string([.. name[(name.LastIndexOfAny(['/', '\\', ':']) + 1)..].Where(c => !char.IsControl(c) && !"<>\"|?*".Contains(c))]).Trim(' ', '.');
        return name.Length == 0 ? "file" : name.Length > 80 ? name[^80..] : name;
    }

    static string EndingOf(string? kind) => kind?.Split(';')[0].Trim().ToLowerInvariant() switch
    {
        "image/png" => ".png", "image/jpeg" or "image/jpg" => ".jpg", "image/gif" => ".gif", "image/webp" => ".webp", "image/svg+xml" => ".svg",
        "audio/wav" or "audio/x-wav" or "audio/wave" => ".wav", "audio/mpeg" or "audio/mp3" => ".mp3", "audio/ogg" => ".ogg", "audio/flac" => ".flac",
        "application/pdf" => ".pdf", "application/json" => ".json", "text/plain" => ".txt", "text/csv" => ".csv", "text/html" => ".html", "application/zip" => ".zip", _ => ".bin",
    };

    static string Why(ToolServer server, Exception ex) => Inside<SignInException>(ex)?.Message ?? ex switch
    {
        OperationCanceledException or TimeoutException => $"{server.Name} didn't respond in time.",
        _ when !server.HasKey && IsNo(ex) => $"{server.Name} needs you to sign in or enter a key.",
        HttpRequestException { StatusCode: System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden } => $"{server.Name} needs a key, or a different one.",
        HttpRequestException { StatusCode: { } code } => $"{server.Name} answered {(int)code}. The address may be wrong. Many end in /mcp.",
        HttpRequestException => $"{server.Name} can't be reached at {server.Address}." + (OperatingSystem.IsBrowser() ? " It may be blocking websites. If so, you can still use it in the desktop app." : ""),
        _ when server.Program is { } program && !IsThere(program) => $"{program} isn't installed on this computer. {From(program)}",
        _ when server.Program is not null => $"{server.Name} was started but didn't respond: {ex.Message}",
        _ => $"{server.Name}: {ex.Message}",
    };

    /// <summary>Most instructions begin with one of these two, and few say where they come from.</summary>
    static string From(string program) => Path.GetFileNameWithoutExtension(program).ToLowerInvariant() switch
    {
        "npx" or "node" or "npm" => "It comes with Node.js, from nodejs.org.",
        "uvx" or "uv" => "It comes with uv, from docs.astral.sh/uv.",
        "docker" => "It comes with Docker, from docker.com.",
        _ => "Check that its name is right.",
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
        var good = ToolServer.Checked(server) ?? throw new ArgumentException("Enter a name, and either a program or an address that starts with https:// or http://.");
        if (good.Program is not null && !programs) throw new ArgumentException("Browsers can't start programs. Use the desktop app for this.");
        await _turn.WaitAsync();
        try
        {
            var before = await FindAsync(good.Id);
            var whole = good.WithSecretsOf(before is not null && SameTarget(before, good) ? before : null);
            if (good.Secrets?.Keys.FirstOrDefault(k => !whole.Secrets!.ContainsKey(k)) is { } empty)
                throw new ArgumentException(before?.Secrets?.ContainsKey(empty) == true ? $"Enter {empty} again, because it would now be sent to a different server." : $"{empty} has no value.");
            await store.SaveAsync(whole with { Pass = before is not null && SameTarget(before, whole) && !whole.HasKey ? before.Pass : null }); // the page has not seen it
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
        SigningIn? waiting;
        lock (_lock)
        {
            _connections.Remove(id, out closing);
            _signingIn.Remove(id, out waiting);
        }
        waiting?.Stop.Cancel();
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
        lock (_lock) all = [.. _connections.Keys.Union(_signingIn.Keys)];
        await Task.WhenAll(all.Select(CloseAsync));
    }
}
