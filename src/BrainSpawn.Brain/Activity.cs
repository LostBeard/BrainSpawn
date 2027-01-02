using System.Diagnostics;
using SpawnDev.AI;
using SpawnDev.AI.Server;

namespace BrainSpawn.Brain;

/// <summary>One request to the engine, as the Activity page shows it. What was asked and answered is not in it.</summary>
/// <param name="From">Who asked: BrainSpawn itself, a program on this computer, or the name of another device's key.</param>
/// <param name="Route">For example "/api/chat".</param>
/// <param name="Seconds">How long it took, or has taken so far.</param>
/// <param name="Read">Tokens of the prompt that were read.</param>
/// <param name="Kept">Tokens at its start that were still there from the answer before it, and did not have to be read again.</param>
/// <param name="Written">Tokens of the answer.</param>
/// <param name="ReadSpeed">In tokens per second. Null when nothing was read.</param>
/// <param name="WriteSpeed">In tokens per second. Null when nothing was written.</param>
/// <param name="First">Seconds from the request to the first word, or the first thought: with loading the model, when it was not there yet. Null when nothing was written.</param>
/// <param name="State">"running", "done", "stopped" or "failed".</param>
public sealed record ServedRequest(int Id, DateTime At, string From, string Route, string? Model, string State, double Seconds, int Read = 0, int Kept = 0, int Written = 0, double? ReadSpeed = null, double? WriteSpeed = null, double? First = null);

/// <param name="Bytes">Of memory it takes now.</param>
/// <param name="Chat">How much of a chat it can hold, in tokens. 0 when it is not for chat.</param>
public sealed record LoadedModel(string Name, long Bytes, int Chat);

/// <param name="Chip">Null while the engine has not been started: nobody has asked for anything yet.</param>
/// <param name="Memory">Of the chip, in bytes.</param>
public sealed record ActivityState(string? Chip, long Memory, IReadOnlyList<LoadedModel> Loaded, IReadOnlyList<ServedRequest> Requests);

/// <summary>The last requests to the engine. They are kept in memory only, and are gone when the app is closed.</summary>
public sealed class Activity
{
    /// <summary>Who asked, when it was BrainSpawn's own window.</summary>
    public const string Own = "BrainSpawn";

    const int Most = 100;

    sealed class Entry(int id, string from, string route, string? model)
    {
        public int Id => id;
        public string From => from;
        public string Route => route;
        public string? Model => model;
        public DateTime At { get; } = DateTime.UtcNow;
        public Stopwatch Clock { get; } = Stopwatch.StartNew();
        public string State = "running";
        public int Read, Kept, Written, Passes;
        public double ReadMs, WriteMs;
        public double? First;
    }

    /// <summary>Passes everything on, and remembers how it was answered.</summary>
    sealed class WatchedAnswer(IAiServerTransport inner) : IAiServerTransport
    {
        public int Status { get; private set; }
        public CancellationToken Aborted => inner.Aborted;
        public Task WriteJsonAsync(int statusCode, object payload) { Status = statusCode; return inner.WriteJsonAsync(statusCode, payload); }
        public Task WriteJsonAsync(int statusCode, object payload, IReadOnlyDictionary<string, string> headers) { Status = statusCode; return inner.WriteJsonAsync(statusCode, payload, headers); }
        public Task WriteTextAsync(int statusCode, string text) { Status = statusCode; return inner.WriteTextAsync(statusCode, text); }
        public Task StartEventStreamAsync(AiEventStreamKind kind) => inner.StartEventStreamAsync(kind);
        public Task WriteEventAsync(string? eventName, object payload) => inner.WriteEventAsync(eventName, payload);
        public Task WriteRawAsync(string text) => inner.WriteRawAsync(text);
    }

    readonly Lock _lock = new();
    readonly LinkedList<Entry> _entries = [];
    static readonly AsyncLocal<Entry?> Current = new(); // a tool-calling answer has several passes, and they all belong to one request
    static readonly AsyncLocal<Action<int>?> Counter = new();
    int _last;

    /// <summary>From here on, until the calling method is over, this is told how many tokens were read and written. What a model still had in memory is not read again, and not counted.</summary>
    public static void CountWith(Action<int> counter) => Counter.Value = counter;

    /// <summary>Notes a request while it is answered.</summary>
    /// <param name="work">Answers, and says whether there was such a route.</param>
    public async Task<bool> WatchAsync(string from, string route, string? model, IAiServerTransport answer, Func<IAiServerTransport, Task<bool>> work)
    {
        var watched = new WatchedAnswer(answer);
        Entry entry;
        lock (_lock)
        {
            entry = new(++_last, from, route, model);
            _entries.AddFirst(entry);
            if (_entries.Count > Most) _entries.RemoveLast();
        }
        Current.Value = entry;
        var state = "failed";
        try
        {
            var known = await work(watched);
            state = answer.Aborted.IsCancellationRequested && entry.Passes == 0 ? "stopped" : watched.Status >= 400 ? "failed" : "done"; // some leave as soon as they have read the end
            return known;
        }
        catch (OperationCanceledException) when (answer.Aborted.IsCancellationRequested) { state = "stopped"; throw; }
        finally { lock (_lock) { entry.Clock.Stop(); entry.State = state; } }
    }

    /// <summary>The engine has read and written something for the request that is being answered.</summary>
    /// <param name="complete">False: it was stopped on the way.</param>
    public void Add(AiChatTimings timings, int prompt, int kept, int written, bool complete = true)
    {
        Counter.Value?.Invoke(Math.Max(0, prompt - kept) + written);
        if (Current.Value is not { } entry) return;
        lock (_lock)
        {
            if (complete) entry.Passes++;
            if (written > 0) entry.First ??= Math.Max(0, entry.Clock.Elapsed.TotalSeconds - (timings.EvalMs ?? 0) / 1000); // this is told at the end of a pass: what it wrote for began with the first word
            entry.Read += Math.Max(0, prompt - kept);
            entry.Kept += kept;
            entry.Written += written;
            entry.ReadMs += timings.PromptEvalMs ?? 0;
            entry.WriteMs += timings.EvalMs ?? 0;
        }
    }

    public IReadOnlyList<ServedRequest> Requests
    {
        get
        {
            lock (_lock)
                return [.. _entries.Select(e => new ServedRequest(e.Id, e.At, e.From, e.Route, e.Model, e.State, e.Clock.Elapsed.TotalSeconds, e.Read, e.Kept, e.Written, Speed(e.Read, e.ReadMs), Speed(e.Written, e.WriteMs), e.First))];
            static double? Speed(int tokens, double ms) => tokens > 1 && ms > 0 ? tokens / ms * 1000 : null;
        }
    }
}
