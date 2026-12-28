using System.Diagnostics;

namespace BrainSpawn.Brain;

/// <summary>
/// Of a mixture of experts most stays in ordinary memory: 21 GB of Qwen4 35B-A3B. When it is dropped, .NET keeps that until it tidies up some day. The next model then finds no room, and the library leaves its experts in
/// the file: on an RTX 2060 it wrote 1.5 tokens a second instead of 9 after another length of chat was chosen, and 3 instead of 24 (2026-12-28).
/// </summary>
public static class UsedMemory
{
    const long Much = 1_000_000_000;

    /// <summary>Gives back at once what is not used any more, if that can be a lot. It takes a moment, and is for when a model has been dropped.</summary>
    /// <param name="much">With less than this in use, nothing is done.</param>
    public static void GiveBack(Action<string> log, long much = Much)
    {
        var before = GC.GetTotalMemory(false);
        if (before < much) return;
        var clock = Stopwatch.StartNew();
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        var given = Math.Max(0, before - GC.GetTotalMemory(false));
        var collected = clock.ElapsedMilliseconds;
        var free = Settled(Free, Thread.Sleep);
        log($"gave back {ModelInfo.InWords(given)} of memory in {collected} ms, {ModelInfo.InWords(free)} free after {clock.ElapsedMilliseconds} ms");
    }

    /// <summary>What is free, as the library sees it. What .NET says about that is as old as its last collection.</summary>
    static long Free()
    {
        GC.Collect(0);
        var info = GC.GetGCMemoryInfo(GCKind.Any);
        return info.TotalAvailableMemoryBytes - info.MemoryLoadBytes;
    }

    /// <summary>
    /// Waits until the free memory has not risen for half a second, for three seconds at most. Windows needs a moment for 21 GB: half a second after they were given back, 4 GB more were free (RTX 2060 PC, 2026-12-28).
    /// </summary>
    public static long Settled(Func<long> free, Action<int> wait)
    {
        const int Step = 100, Calm = 5, Most = 30;
        var most = free();
        for (int i = 0, calm = 0; i < Most && calm < Calm; i++)
        {
            wait(Step);
            var now = free();
            calm = now > most ? 0 : calm + 1;
            most = Math.Max(most, now);
        }
        return most;
    }
}
