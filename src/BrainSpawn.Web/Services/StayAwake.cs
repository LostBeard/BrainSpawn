using BrainSpawn.Hive;
using BrainSpawn.Web.Brain;
using SpawnDev.SpawnJS;
using SpawnDev.SpawnJS.JSObjects;

namespace BrainSpawn.Web.Services;

/// <summary>
/// Keeps the screen on while this page computes or downloads something. A phone turns its screen off after a minute or less, and then its browser stops the page: the download stands still, and the other
/// devices lose this one. The browser takes the lock back whenever the page is out of sight, so it is asked for again and again: Safari gives it only in the seconds after a tap (iPhone 17, 01-02). Locking the phone by hand or changing to another app still stops the page.
/// </summary>
public sealed class StayAwake(SpawnJSRuntime js, WorkerEngine engine, IHive hive, LocalStore store)
{
    const string Key = "awake.hive";
    static readonly TimeSpan Between = TimeSpan.FromSeconds(2);
    WakeLockSentinel? _held;
    bool _watching, _refused;

    /// <summary>The browser can do it. Only pages with a safe address can.</summary>
    public bool Possible { get { using var locks = js.Get<WakeLock?>("navigator.wakeLock"); return locks is not null; } }

    /// <summary>Also while this page only waits for questions of the other devices in the hive. That costs battery, so the user decides.</summary>
    public bool ForOthers { get => store.Get(Key) == "on"; set => store.Set(Key, value ? "on" : null); }

    public async Task WatchAsync()
    {
        if (_watching || !Possible) return;
        _watching = true;
        while (true)
        {
            try { await LookAsync(); }
            catch (Exception ex) // to save battery, for example: then the screen goes off as always
            {
                if (!_refused) Console.WriteLine($"[awake] the browser does not keep the screen on: {ex.Message}");
                _refused = true;
            }
            await Task.Delay(Between);
        }
    }

    async Task LookAsync()
    {
        if (_held is { Released: true } gone) { gone.Dispose(); _held = null; }
        var wanted = engine.Busy || ForOthers && hive.State is { Lends: true, Devices.Count: > 1 };
        if (wanted && _held is null && !js.Get<bool>("document.hidden"))
        {
            using var locks = js.Get<WakeLock>("navigator.wakeLock");
            _held = await locks.Request("screen");
            _refused = false;
        }
        else if (!wanted && _held is { } held)
        {
            _held = null;
            await held.Release();
            held.Dispose();
        }
    }
}
