using System.Runtime.CompilerServices;

namespace BrainSpawn.TestTools;

/// <summary>
/// The equipment of a test run holds four threads of .NET's shared pool as long as it runs: two are the test program's own, and most likely two read what Playwright's driver writes. A PC with four processors begins with
/// four, so the hive and the servers in the tests had none and stood still for up to 5 seconds at a time (seen in the stacks of all threads, 2026-12-29). The app itself does not have these four.
/// </summary>
static class TestsHoldThreads
{
#pragma warning disable CA2255 // a test assembly has no Main of its own
    [ModuleInitializer]
    internal static void Begin()
    {
        ThreadPool.GetMinThreads(out var least, out var ports);
        ThreadPool.SetMinThreads(least + 4, ports);
    }
#pragma warning restore CA2255
}
