using System.Diagnostics;
using SpawnDev.AI;

namespace BrainSpawn.Web.Brain;

/// <summary>Where the time goes between sending a question and the first word of the answer. For measurements: ?times=on in the address, and the console tells it.</summary>
public static class Times
{
    static readonly Stopwatch Clock = new();
    static readonly List<string> Said = [];
    static double _last;

    public static bool Wanted { get; set; }

    public static void Begin()
    {
        if (!Wanted) return;
        Said.Clear();
        _last = 0;
        Clock.Restart();
    }

    /// <summary>This has just been done.</summary>
    public static void Mark(string what)
    {
        if (!Wanted || !Clock.IsRunning) return;
        var now = Clock.Elapsed.TotalSeconds;
        Said.Add($"{what} {now - _last:0.000}");
        _last = now;
    }

    public static void End(string what)
    {
        if (!Wanted || !Clock.IsRunning) return;
        Mark(what);
        Clock.Stop();
        Console.WriteLine($"[times] {_last:0.000} s to the first word: {string.Join(", ", Said)}");
    }

    /// <summary>What the engine says about an answer that is complete. It has no figure for pictures: what is left of the whole is mostly for them, with loading the part that sees.</summary>
    public static void Engine(AiChatUsage usage)
    {
        if (!Wanted || usage.Timings is not { } t) return;
        var (read, wrote) = (t.PromptEvalMs ?? 0, t.EvalMs ?? 0);
        Console.WriteLine($"[times] the engine: loading {t.LoadMs / 1000:0.00}, pictures and the rest {(t.TotalMs - t.LoadMs - read - wrote) / 1000:0.00}, {usage.PromptTokens} tokens read in {read / 1000:0.00}, {usage.GeneratedTokens} written in {wrote / 1000:0.00}");
    }
}
