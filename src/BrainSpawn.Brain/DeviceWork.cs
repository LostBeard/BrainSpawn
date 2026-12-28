using SpawnDev.AI;

namespace BrainSpawn.Brain;

/// <summary>How busy a device is and how fast, for whoever chooses between several.</summary>
/// <param name="Power">A rough guess, beside a computer with a graphics card (1). It counts for a model until one of its answers was measured.</param>
/// <param name="Waiting">Questions that are being answered, or wait for that.</param>
/// <param name="Loaded">The models in memory.</param>
/// <param name="Speeds">Of the quickest of the last answers with each model, in tokens per second (<see cref="Recent"/>).</param>
public sealed record DeviceWork(double Power, int Waiting, List<string> Loaded, Dictionary<string, double> Speeds)
{
    /// <summary>In tokens. A shorter answer says little about the speed.</summary>
    public const int Enough = 8;

    /// <summary>The same for a number that is shown. On an RTX 2060 answers of 15 to 50 tokens came at half to three quarters of the speed of longer ones.</summary>
    public const int EnoughToShow = 50;

    /// <summary>For how many questions something counts that is being drawn: they wait until it is done.</summary>
    public const int Drawing = 5;

    /// <summary>
    /// See <see cref="Power"/>. Large cards are fast ones, about: with the same guess for all of them, a laptop with 2 GB that was measured at 18 tokens/s was asked again and again, and a PC with 12 GB
    /// beside it, about six times as fast, never.
    /// </summary>
    public static double PowerOf(bool processor, string chip, long memory) =>
        processor ? 0.1 : chip.Contains("Intel", StringComparison.OrdinalIgnoreCase) ? 0.4 : Math.Clamp(memory / 4e9, 0.5, 3);

    /// <summary>
    /// How many of the last answers count. A device that did something else beside one of them was slow for that one only: with nothing but the last answer it stayed slow, as nobody asked it any more.
    /// </summary>
    public const int Recent = 5;
}

/// <summary>Counts what an engine does that does not count by itself: the one of a page.</summary>
public sealed class WorkLog
{
    readonly Lock _lock = new();
    readonly Dictionary<string, List<double>> _speeds = []; // the newest last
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
        if (usage is not { GeneratedTokens: >= DeviceWork.Enough, DecodeTokensPerSecond: { } speed }) return;
        lock (_lock) _speeds[model] = [.. (_speeds.GetValueOrDefault(model) ?? []).TakeLast(DeviceWork.Recent - 1), speed];
    }

    /// <summary>The model that was used last is the one that is still in memory.</summary>
    public DeviceWork Now(double power)
    {
        lock (_lock) return new(power, _waiting, _last is null ? [] : [_last], _speeds.ToDictionary(s => s.Key, s => s.Value.Max()));
    }
}

/// <summary>It cannot be done just now, because the device is busy. The message says with what, for the user.</summary>
public sealed class BusyException(string message) : IOException(message);
