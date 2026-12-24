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

    /// <summary>Null when it is not there. Throws a <see cref="JsonException"/> when it is damaged.</summary>
    public async Task<T?> ReadAsync(string id)
    {
        T? read = null;
        await InTurnAsync(async folder =>
        {
            if (!await HasAsync(folder, id)) return;
            using var file = await folder.GetFileHandle(id + ".json");
            using var content = await file.GetFile();
            read = JsonSerializer.Deserialize(await content.Text(), type);
        });
        return read;
    }

    static async Task<bool> HasAsync(FileSystemDirectoryHandle folder, string id)
    {
        var found = false;
        foreach (var (entry, handle) in await folder.EntriesList()) { using (handle) found |= entry == id + ".json"; }
        return found;
    }

    public Task SaveAsync(string id, T one) => InTurnAsync(async folder =>
    {
        using var file = await folder.GetFileHandle(id + ".json", true);
        using var stream = await file.CreateWritable();
        await stream.Write(JsonSerializer.Serialize(one, type));
        await stream.Close(); // only now is the old file replaced
    });

    public Task DeleteAsync(string id) => InTurnAsync(async folder => { if (await HasAsync(folder, id)) await folder.RemoveEntry(id + ".json"); });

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
