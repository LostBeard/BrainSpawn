using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using SpawnDev.SpawnJS.JSObjects;

namespace BrainSpawn.Web.Chat;

/// <summary>Things of one kind, a JSON file each, in the browser's private storage of this site. They never leave the device.</summary>
public sealed class JsonFolder<T>(string name, JsonTypeInfo<T> type) where T : class
{
    readonly SemaphoreSlim _turn = new(1); // saving and deleting the same one, in the order they were asked for

    async Task<FileSystemDirectoryHandle> FolderAsync()
    {
        using var navigator = new Navigator();
        using var storage = navigator.Storage;
        using var root = await storage.GetDirectory();
        return await root.GetDirectoryHandle(name, true);
    }

    /// <summary>All of them. A file that cannot be read is left alone and skipped.</summary>
    public async Task<List<T>> ListAsync()
    {
        var found = new List<T>();
        using var folder = await FolderAsync();
        foreach (var (entry, handle) in await folder.EntriesList())
        {
            using (handle)
            {
                if (!entry.EndsWith(".json", StringComparison.Ordinal)) continue;
                try
                {
                    using var file = await folder.GetFileHandle(entry);
                    using var content = await file.GetFile();
                    if (JsonSerializer.Deserialize(await content.Text(), type) is { } one) found.Add(one);
                }
                catch (JsonException ex) { Console.WriteLine($"[{name}] {entry} could not be read: {ex.Message}"); }
            }
        }
        return found;
    }

    public Task SaveAsync(string id, T one) => InTurnAsync(async folder =>
    {
        using var file = await folder.GetFileHandle(id + ".json", true);
        using var stream = await file.CreateWritable();
        await stream.Write(JsonSerializer.Serialize(one, type));
        await stream.Close(); // only now is the old file replaced
    });

    public Task DeleteAsync(string id) => InTurnAsync(folder => folder.RemoveEntry(id + ".json"));

    async Task InTurnAsync(Func<FileSystemDirectoryHandle, Task> work)
    {
        await _turn.WaitAsync();
        try
        {
            using var folder = await FolderAsync();
            await work(folder);
        }
        finally { _turn.Release(); }
    }
}
