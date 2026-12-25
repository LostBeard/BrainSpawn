namespace BrainSpawn.Brain;

/// <summary>What a server gave after the user had signed in there. It is as good as a password, so a page is only told that there is one.</summary>
/// <param name="Lasts">Seconds after <paramref name="Since"/>. Then <paramref name="Refresh"/> gets the next one.</param>
/// <param name="Client">What BrainSpawn is called there, with its own secret if it got one, and how it shows that.</param>
/// <param name="Issuer">Who gave it. It is shown to nobody else.</param>
public sealed record Pass(string? Token = null, string? Type = null, string? Refresh = null, int? Lasts = null, DateTimeOffset Since = default, string? Scope = null,
    string? Client = null, string? ClientSecret = null, string? ClientMethod = null, string? Issuer = null);

/// <param name="Address">Where the user signs in. Null: it was not needed.</param>
public sealed record SignInPage(string? Address);

/// <summary>Its message is for the user.</summary>
public sealed class SignInException(string message) : Exception(message);

/// <summary>Where the page on which the user signs in sends them back to, and who waits for them there.</summary>
public sealed class WayBack
{
    readonly Dictionary<string, TaskCompletionSource<IReadOnlyDictionary<string, string>>> _waiting = [];

    /// <summary>Null while there is none.</summary>
    public Uri? Address { get; set; }

    /// <param name="state">A secret of this one sign-in. Whoever comes back with another was not sent by us.</param>
    public async Task<IReadOnlyDictionary<string, string>> WaitAsync(string state, CancellationToken stop)
    {
        var answer = new TaskCompletionSource<IReadOnlyDictionary<string, string>>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_waiting) _waiting[state] = answer;
        try { return await answer.Task.WaitAsync(stop); }
        finally { lock (_waiting) _waiting.Remove(state); }
    }

    /// <summary>Somebody came back.</summary>
    /// <returns>False when nobody waits for them, or no longer.</returns>
    public bool Arrived(string query)
    {
        var said = Read(query);
        if (!IsAnswer(said)) return false;
        lock (_waiting) return _waiting.Remove(said["state"], out var answer) && answer.TrySetResult(said);
    }

    public static bool IsAnswer(IReadOnlyDictionary<string, string> said) => said.ContainsKey("state") && (said.ContainsKey("code") || said.ContainsKey("error"));

    /// <summary>"?code=a&amp;state=b". Of two with one name, the first.</summary>
    public static Dictionary<string, string> Read(string query)
    {
        var read = new Dictionary<string, string>();
        foreach (var part in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = part.Split('=', 2);
            read.TryAdd(Plain(pair[0]), pair.Length > 1 ? Plain(pair[1]) : "");
        }
        return read;

        static string Plain(string text) => Uri.UnescapeDataString(text.Replace('+', ' '));
    }
}
