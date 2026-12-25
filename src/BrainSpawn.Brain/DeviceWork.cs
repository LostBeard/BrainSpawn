using SpawnDev.AI;

namespace BrainSpawn.Brain;

/// <summary>How busy a device is and how fast, for whoever chooses between several.</summary>
/// <param name="Power">A rough guess, beside a computer with a graphics card (1). It counts for a model until one of its answers was measured.</param>
/// <param name="Waiting">Questions that are being answered, or wait for that.</param>
/// <param name="Loaded">The models in memory.</param>
/// <param name="Speeds">Of the last answer with each model, in tokens per second.</param>
public sealed record DeviceWork(double Power, int Waiting, List<string> Loaded, Dictionary<string, double> Speeds)
{
    /// <summary>In tokens. A shorter answer says little about the speed.</summary>
    public const int Enough = 8;
}

/// <summary>Counts what an engine does that does not count by itself: the one of a page.</summary>
public sealed class WorkLog
{
    readonly Lock _lock = new();
    readonly Dictionary<string, double> _speeds = [];
    int _waiting;
    string? _last;

    /// <summary>One more question, until the result is disposed of.</summary>
    public IDisposable Begin(string model)
    {
        lock (_lock) (_waiting, _last) = (_waiting + 1, model);
        return new Question(this);
    }

    sealed class Question(WorkLog log) : IDisposable
    {
        int _over;
        public void Dispose() { if (Interlocked.Exchange(ref _over, 1) == 0) lock (log._lock) log._waiting--; }
    }

    public void Measured(string model, AiChatUsage usage)
    {
        if (usage is { GeneratedTokens: >= DeviceWork.Enough, DecodeTokensPerSecond: { } speed }) lock (_lock) _speeds[model] = speed;
    }

    /// <summary>The model that was used last is the one that is still in memory.</summary>
    public DeviceWork Now(double power)
    {
        lock (_lock) return new(power, _waiting, _last is null ? [] : [_last], new(_speeds));
    }
}

/// <summary>It cannot be done just now, because the device is busy. The message says with what, for the user.</summary>
public sealed class BusyException(string message) : IOException(message);
