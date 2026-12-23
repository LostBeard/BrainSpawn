using SpawnDev.SpawnJS;
using SpawnDev.SpawnJS.JSObjects;

namespace BrainSpawn.Web.Services;

/// <summary>Small settings in the browser's localStorage. Private windows and full disks may refuse it: a setting is then lost, never the app.</summary>
public sealed class LocalStore(SpawnJSRuntime js)
{
    public string? Get(string key)
    {
        try
        {
            using var storage = js.Get<Storage>("localStorage");
            return storage.GetItem(key);
        }
        catch (Exception) { return null; }
    }

    /// <summary>Stores the value, or removes the key for null. False when the browser refused.</summary>
    public bool Set(string key, string? value)
    {
        try
        {
            using var storage = js.Get<Storage>("localStorage");
            if (value is null) storage.RemoveItem(key); else storage.SetItem(key, value);
            return true;
        }
        catch (Exception) { return false; }
    }
}
