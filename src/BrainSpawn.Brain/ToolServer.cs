using System.Text;
using System.Text.Json;

namespace BrainSpawn.Brain;

/// <summary>Somebody else's tools: a server that speaks MCP, at an address or as a program on this computer.</summary>
/// <param name="Id">Its tools' names begin with it. It stays when the user calls the server something else.</param>
/// <param name="Address">Of a server on the network. Null: it is a program.</param>
/// <param name="Program">What to start, on the desktop only: a browser cannot.</param>
/// <param name="Secrets">HTTP headers for an address, environment variables for a program: keys, mostly. A page is told their names only.</param>
/// <param name="On">Off: it is neither started nor asked.</param>
/// <param name="Pass">After the user has signed in there. A page is told an empty one.</param>
public sealed record ToolServer(string Id, string Name, string? Address = null, string? Program = null, IReadOnlyList<string>? Arguments = null, IReadOnlyDictionary<string, string>? Secrets = null, bool On = true, Pass? Pass = null)
{
    public const int LongestName = 40, LongestId = 24;

    /// <summary>Between the server's id and the tool's own name. No id and no tool of BrainSpawn has it, so none can pass for another.</summary>
    public const string Mark = "__";

    /// <summary>It names a file too, and Windows keeps some names for itself.</summary>
    public static bool IsId(string? id) => id is { Length: > 0 and <= LongestId } && id.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-') && !IsDevice(id);

    static bool IsDevice(string id) => id is "con" or "prn" or "aux" or "nul" || id.Length == 4 && (id.StartsWith("com") || id.StartsWith("lpt")) && char.IsAsciiDigit(id[3]);

    /// <summary>"My Files" is my-files, and my-files-2 when there is one already.</summary>
    public static string NewId(string name, IEnumerable<string> taken)
    {
        var plain = new StringBuilder();
        foreach (var c in name.ToLowerInvariant())
            if (char.IsAsciiLetterOrDigit(c)) plain.Append(c);
            else if (plain.Length > 0 && plain[^1] != '-') plain.Append('-');
        var start = plain.ToString().Trim('-') is { Length: > 0 } some ? some : "tools";
        if (start.Length > LongestId - 4) start = start[..(LongestId - 4)].Trim('-');
        if (IsDevice(start)) start += "-0";
        var (id, all) = (start, taken.ToHashSet());
        for (var i = 2; all.Contains(id); i++) id = $"{start}-{i}";
        return id;
    }

    /// <summary>What another version or a curious user may have stored, brought back to what the app takes. Null when it leads nowhere.</summary>
    public static ToolServer? Checked(ToolServer? read)
    {
        if (read is null || !IsId(read.Id) || string.IsNullOrWhiteSpace(read.Name)) return null;
        var address = Uri.TryCreate(read.Address?.Trim(), UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp) ? uri.ToString() : null;
        var program = address is null && !string.IsNullOrWhiteSpace(read.Program) ? read.Program.Trim() : null;
        var name = read.Name.Trim();
        return address is null && program is null ? null : read with { Name = name.Length > LongestName ? name[..LongestName] : name, Address = address, Program = program, Arguments = program is null ? null : read.Arguments };
    }

    /// <summary>What is sent there leaves this device.</summary>
    public bool Outside => Address is not null && !(Uri.TryCreate(Address, UriKind.Absolute, out var uri) && uri.IsLoopback);

    /// <summary>As a page may see it.</summary>
    public ToolServer WithoutSecrets() => this with { Secrets = Secrets?.ToDictionary(s => s.Key, _ => ""), Pass = Pass is null ? null : new() };

    /// <summary>
    /// For a file that may leave this device. Keys are not only among the secrets: some servers want them in their address, and some programs behind a word like --api-key. The names of what is
    /// missing stay, so that the user sees what to fill in.
    /// </summary>
    public ToolServer WithoutKeys()
    {
        var (address, arguments) = (Address, new List<string>());
        if (address is not null && Uri.TryCreate(address, UriKind.Absolute, out var uri)) address = uri.GetComponents(UriComponents.SchemeAndServer | UriComponents.Path, UriFormat.UriEscaped);
        var next = false;
        foreach (var argument in Arguments ?? [])
        {
            var name = argument.Split('=', 2);
            if (next && !argument.StartsWith('-')) arguments.Add("");
            else arguments.Add(name.Length == 2 && IsKey(name[0]) ? name[0] + "=" : argument);
            next = name.Length == 1 && argument.StartsWith('-') && IsKey(argument);
        }
        return WithoutSecrets() with { Address = address, Arguments = Arguments is null ? null : arguments, Pass = null };

        static bool IsKey(string name) => new[] { "key", "token", "secret", "password", "passwd", "auth", "credential", "bearer" }.Any(w => name.Contains(w, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>It is asked with a key of the user's. Then there is no signing in.</summary>
    public bool HasKey => Secrets?.Keys.Any(k => k.Equals("Authorization", StringComparison.OrdinalIgnoreCase)) == true;

    /// <summary>What was left empty is what it was.</summary>
    public ToolServer WithSecretsOf(ToolServer? before) => Secrets is null ? this : this with
    {
        Secrets = Secrets.Select(s => (s.Key, Value: s.Value.Length > 0 ? s.Value : before?.Secrets?.GetValueOrDefault(s.Key) ?? "")).Where(s => s.Value.Length > 0).ToDictionary(s => s.Key, s => s.Value),
    };

    /// <summary>The program and what it is given, as one would type it.</summary>
    public string CommandLine => Program is null ? "" : string.Join(' ', new[] { Program }.Concat(Arguments ?? []).Select(p => p.Length == 0 || p.Any(char.IsWhiteSpace) ? $"\"{p}\"" : p));

    /// <summary>npx -y "C:\My tools\server" is three parts. A backslash is just that: these are Windows paths, mostly.</summary>
    public static List<string> Parts(string line)
    {
        var (parts, part, quoted, begun) = (new List<string>(), new StringBuilder(), false, false);
        foreach (var c in line)
        {
            if (c == '"') (quoted, begun) = (!quoted, true);
            else if (!quoted && char.IsWhiteSpace(c)) { if (begun) parts.Add(part.ToString()); part.Clear(); begun = false; }
            else { part.Append(c); begun = true; }
        }
        if (begun) parts.Add(part.ToString());
        return parts;
    }

    /// <summary>
    /// What the instructions of nearly every server give to paste: { "mcpServers": { "name": { "command": ..., "args": [...], "env": {...} } } }, or with "url" and "headers". VS Code
    /// says "servers". Throws a <see cref="FormatException"/> that says what is missing.
    /// </summary>
    public static List<ToolServer> FromJson(string text, IEnumerable<string> taken)
    {
        text = text.Trim();
        if (text.StartsWith('"')) text = "{" + text.TrimEnd(',') + "}"; // the inside only, copied out of a longer file
        JsonDocument read;
        try { read = JsonDocument.Parse(text, new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }); }
        catch (JsonException) { throw new FormatException("That's incomplete. Copy everything from the first { to the last }."); }
        using (read)
        {
            var (root, found, ids) = (read.RootElement, new List<ToolServer>(), taken.ToList());
            foreach (var around in (string[])["mcp", "mcpServers", "servers"]) if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty(around, out var inside) && inside.ValueKind == JsonValueKind.Object) root = inside;
            if (root.ValueKind != JsonValueKind.Object) throw new FormatException("It doesn't contain a server.");
            if (IsServer(root)) Add("Tools", root);
            else foreach (var one in root.EnumerateObject()) if (one.Value.ValueKind == JsonValueKind.Object && IsServer(one.Value)) Add(one.Name, one.Value);
            return found.Count > 0 ? found : throw new FormatException("It contains no server with a \"command\" or a \"url\".");

            void Add(string name, JsonElement from)
            {
                var server = Checked(new(NewId(name, ids), name, Text(from, "url") ?? Text(from, "serverUrl"), Text(from, "command"),
                    from.TryGetProperty("args", out var given) && given.ValueKind == JsonValueKind.Array ? [.. given.EnumerateArray().Select(a => a.ToString())] : [],
                    (from.TryGetProperty("headers", out var secrets) || from.TryGetProperty("env", out secrets)) && secrets.ValueKind == JsonValueKind.Object ? secrets.EnumerateObject().ToDictionary(s => s.Name, s => s.Value.ToString()) : null))
                    ?? throw new FormatException($"The address of {name} has to begin with https:// or http://.");
                ids.Add(server.Id);
                found.Add(server);
            }
        }

        static string? Text(JsonElement from, string name) => from.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        static bool IsServer(JsonElement from) => Text(from, "command") is not null || Text(from, "url") is not null || Text(from, "serverUrl") is not null;
    }
}

/// <param name="Problem">Why its tools are not here. Null when they are, or when it is off.</param>
/// <param name="SignIn">Signing in may help.</param>
public sealed record ToolServerState(string Id, IReadOnlyList<ToolInfo> Tools, string? Problem = null, bool SignIn = false);

/// <summary>A tool a page wants to have used.</summary>
public sealed record ToolCall(string Name, string Arguments);

/// <summary>Where the servers of this device are kept, keys and all.</summary>
public interface IToolServerStore
{
    Task<List<ToolServer>> ListAsync();
    Task SaveAsync(ToolServer server);
    Task DeleteAsync(string id);
}

/// <summary>What a page needs of them, wherever it asks from. The keys it gives are never told again.</summary>
public interface IToolServers : IToolBox
{
    /// <summary>Whether a program on this computer can be one.</summary>
    bool CanStartPrograms { get; }
    /// <summary>All of them, without connecting to any.</summary>
    Task<List<ToolServer>> ServersAsync();
    /// <summary>Connects to one, when it is on, and says what it has.</summary>
    /// <param name="again">Begin anew: it may have other tools now.</param>
    Task<ToolServerState> LookAsync(string id, bool again = false);
    /// <summary>Adds it, or replaces the one with its id. A secret without a value is left as it was. Throws an <see cref="ArgumentException"/> when it is none.</summary>
    Task SaveAsync(ToolServer server);
    Task RemoveAsync(string id);
    /// <summary>Begins to sign in, and says where the user does it. Throws an <see cref="ArgumentException"/> that says why not.</summary>
    Task<SignInPage> SignInAsync(string id);
    /// <summary>Waits until they have, or have not. What it then has, as <see cref="LookAsync"/> says it.</summary>
    Task<ToolServerState> SignedInAsync(string id, CancellationToken stop = default);
    /// <summary>Forgets what the server gave, and ends a sign-in that has begun.</summary>
    Task SignOutAsync(string id);
}

/// <summary>BrainSpawn's own tools, and those of the servers.</summary>
public sealed class AllTools(OwnTools own, IToolServers servers) : IToolBox
{
    static bool IsOwn(string name) => !name.Contains(ToolServer.Mark, StringComparison.Ordinal);

    public async Task<IReadOnlyList<ToolInfo>> ListAsync(IReadOnlyCollection<string>? only = null) =>
        [.. await own.ListAsync(only), .. only is null || !only.All(IsOwn) ? await servers.ListAsync(only) : []];

    public Task<ToolResult> UseAsync(string name, string arguments, CancellationToken stop) => IsOwn(name) ? own.UseAsync(name, arguments, stop) : servers.UseAsync(name, arguments, stop);
}
