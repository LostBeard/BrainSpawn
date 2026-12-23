using SpawnDev.SpawnJS.JSObjects;

namespace BrainSpawn.Web.Brain;

/// <summary>Room for downloads in the browser's private storage of this site.</summary>
public static class Room
{
    /// <summary>
    /// Whether this many bytes fit. Asking the browser is useless: Chrome names a made up number on purpose (10 GB, or 2 GB in a private window
    /// that really has a few hundred MB). So the space is reserved and given straight back, which takes milliseconds, writes nothing, and also
    /// notices a full disk.
    /// </summary>
    public static async Task<bool> FitsAsync(long bytes)
    {
        using var navigator = new Navigator();
        using var storage = navigator.Storage;
        using var root = await storage.GetDirectory();
        var name = $"room-{Guid.NewGuid():N}";
        using var file = await root.GetFileHandle(name, true);
        using var stream = await file.CreateWritable();
        try
        {
            await stream.Truncate(bytes);
            return true;
        }
        catch (JSException) { return false; }
        finally
        {
            try { await stream.Abort(); }
            catch (JSException) { } // a refused stream is closed already
            await root.RemoveEntry(name);
        }
    }

    /// <summary>Asks the browser not to clear models and chats by itself when the disk gets full. It may say no; everything works without it.</summary>
    public static async Task KeepAsync()
    {
        try
        {
            using var navigator = new Navigator();
            using var storage = navigator.Storage;
            Console.WriteLine($"[storage] kept by the browser: {await storage.Persist()}");
        }
        catch (JSException ex) { Console.WriteLine($"[storage] could not ask to keep it: {ex.Message}"); }
    }
}
