using System.Diagnostics;
using System.Runtime.InteropServices;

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
        var seen = Renewed(Free, Seen, GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 50, Thread.Sleep);
        log($"gave back {ModelInfo.InWords(given)} of memory in {collected} ms; after {clock.ElapsedMilliseconds} ms {ModelInfo.InWords(free)} are free, and .NET says {ModelInfo.InWords(seen)}");
    }

    /// <summary>What is free now: on Windows what Windows says, elsewhere what .NET says.</summary>
    static long Free()
    {
        var status = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        return OperatingSystem.IsWindows() && GlobalMemoryStatusEx(ref status) ? (long)status.AvailablePhysical : Seen();
    }

    /// <summary>What .NET says is free, after a full collection. The library decides by this figure where the experts go.</summary>
    static long Seen()
    {
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true);
        var info = GC.GetGCMemoryInfo(GCKind.Any);
        return info.TotalAvailableMemoryBytes - info.MemoryLoadBytes;
    }

    /// <summary>Waits until the free memory has not risen for half a second, for three seconds at most. Windows needs a moment for 21 GB.</summary>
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

    /// <summary>
    /// Looks until .NET has seen what is really free, twenty times at most. Its figure once stood still at 22.6 GB while Windows had 29 GB free, and the experts of Qwen4 35B-A3B stayed in the file although there was room
    /// (RTX 2060 PC, 2026-12-28). Why it stood still is not known.
    /// </summary>
    /// <param name="margin">.NET counts in hundredths of all memory, so it is never exact.</param>
    public static long Renewed(Func<long> free, Func<long> seen, long margin, Action<int> wait)
    {
        const int Step = 100, Most = 20;
        var last = seen();
        for (int i = 1; i < Most && last < free() - margin; i++)
        {
            wait(Step);
            last = seen();
        }
        return last;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MemoryStatus
    {
        public uint Length, Load;
        public ulong TotalPhysical, AvailablePhysical, TotalPageFile, AvailablePageFile, TotalVirtual, AvailableVirtual, AvailableExtended;
    }

    [DllImport("kernel32.dll")]
    static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
}
