namespace BrainSpawn.Brain;

/// <summary>
/// Makes up for threads of .NET's shared pool that somebody holds for a long time. The pool begins with one for each processor and adds more only slowly: about one in half a second, and while the
/// processor is busy one in 4 to 5 seconds. With all of them held, answers, pages and the hive stand still for that long. For threads that are known to be held, and for nothing else: elsewhere it would only
/// hide who holds them.
/// </summary>
public static class HeldThreads
{
    static readonly object Changing = new();

    /// <summary>The pool begins with so many more, until this is disposed.</summary>
    public static IDisposable MakeUpFor(int threads)
    {
        Change(threads);
        return new Back(threads);
    }

    static void Change(int by)
    {
        if (OperatingSystem.IsBrowser()) return;
        lock (Changing)
        {
            ThreadPool.GetMinThreads(out var least, out var ports);
            ThreadPool.SetMinThreads(least + by, ports);
        }
    }

    sealed class Back(int threads) : IDisposable
    {
        int _given = threads;
        public void Dispose() { if (Interlocked.Exchange(ref _given, 0) is > 0 and var held) Change(-held); }
    }
}
