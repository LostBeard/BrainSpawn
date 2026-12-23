using System.Security.Cryptography;
using System.Text;

namespace BrainSpawn.Desktop;

/// <summary>
/// One BrainSpawn for each data folder. A second start hands its wish to the first and ends: show the window, or quit (--quit).
/// </summary>
sealed class SingleInstance : IDisposable
{
    readonly EventWaitHandle _show, _quit;
    readonly Mutex _mutex;
    readonly List<RegisteredWaitHandle> _waits = [];

    SingleInstance(EventWaitHandle show, EventWaitHandle quit, Mutex mutex) => (_show, _quit, _mutex) = (show, quit, mutex);

    /// <summary>Null when another one runs (it has been told) or when there is nothing to quit.</summary>
    public static SingleInstance? Take(string folder, bool quit)
    {
        // Named events exist on Windows only. Elsewhere every start is on its own until the tray is there too.
        var id = OperatingSystem.IsWindows() ? @"Local\BrainSpawn-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(folder.ToUpperInvariant())))[..16] : null;
        var instance = new SingleInstance(
            new EventWaitHandle(false, EventResetMode.AutoReset, id is null ? null : id + "-show"),
            new EventWaitHandle(false, EventResetMode.AutoReset, id is null ? null : id + "-quit"),
            new Mutex(false, id));
        bool mine;
        try { mine = instance._mutex.WaitOne(0); }
        catch (AbandonedMutexException) { mine = true; } // the last one crashed
        if (mine && !quit) return instance;
        if (mine) instance._mutex.ReleaseMutex(); else (quit ? instance._quit : instance._show).Set();
        instance.Close();
        return null;
    }

    public void Listen(Action show, Action quit)
    {
        _waits.Add(ThreadPool.RegisterWaitForSingleObject(_show, (_, _) => show(), null, Timeout.Infinite, executeOnlyOnce: false));
        _waits.Add(ThreadPool.RegisterWaitForSingleObject(_quit, (_, _) => quit(), null, Timeout.Infinite, executeOnlyOnce: false));
    }

    void Close()
    {
        _mutex.Dispose();
        _show.Dispose();
        _quit.Dispose();
    }

    public void Dispose()
    {
        foreach (var wait in _waits) wait.Unregister(null);
        _mutex.ReleaseMutex();
        Close();
    }
}
