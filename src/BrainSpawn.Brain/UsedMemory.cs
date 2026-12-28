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
        GC.Collect(0); // what .NET says about free memory is as old as its last look
        log($"gave back {ModelInfo.InWords(Math.Max(0, before - GC.GetTotalMemory(false)))} of memory in {clock.ElapsedMilliseconds} ms");
    }
}
