using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Runtime.CompilerServices;

namespace BrainSpawn.TestTools;

/// <summary>
/// Ends a test run at the first reset of a graphics driver. Tests that went on after one have taken the whole computer down twice: a blue screen on 2026-12-25, a freeze on 2026-12-28. To say so in a failed
/// test is not enough, because the tests beside it keep the chip busy. So the process ends, and its work on the chip with it.
/// </summary>
public static class DriverWatch
{
    /// <summary>"Display driver ... stopped responding and has successfully recovered."</summary>
    public const string Resets = "*[System[Provider[@Name='Display'] and (EventID=4101)]]";
    static IDisposable? _watch; // or it would be collected

#pragma warning disable CA2255 // a test assembly has no Main of its own
    [ModuleInitializer]
    internal static void Begin()
    {
        if (!OperatingSystem.IsWindows()) return;
        _watch = Watch("System", Resets, text =>
        {
            Console.Error.WriteLine($"STOPPED: a graphics driver was reset during the tests ({text}). Do not start them again before the cause is known.");
            Console.Error.Flush();
            Process.GetCurrentProcess().Kill(); // not Exit: that waits for a chip that may not answer any more
        });
    }
#pragma warning restore CA2255

    /// <summary>Tells of each new event, not of those that are there already.</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public static IDisposable Watch(string log, string query, Action<string> happened)
    {
        var watcher = new EventLogWatcher(new EventLogQuery(log, PathType.LogName, query));
        watcher.EventRecordWritten += (_, e) => { using var record = e.EventRecord; happened(record is null ? e.EventException?.Message ?? "unknown" : $"{record.ProviderName} {record.Id}, {record.TimeCreated:HH:mm:ss}"); };
        watcher.Enabled = true;
        return watcher;
    }
}
