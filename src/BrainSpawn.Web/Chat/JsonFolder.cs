using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace BrainSpawn.Web.Chat;

/// <summary>Things of one kind, a JSON text each, in the browser's private storage of this site. They never leave the device.</summary>
public sealed class JsonFolder<T>(string name, JsonTypeInfo<T> type) where T : class
{
    readonly SemaphoreSlim _turn = new(1); // saving and deleting the same one, in the order they were asked for

    /// <summary>All of them. One that cannot be read is left alone and skipped.</summary>
    public async Task<List<T>> ListAsync()
    {
        var found = new List<T>();
        foreach (var (entry, text) in await (await Texts.PlaceAsync()).AllAsync(name))
        {
            if (text is null || !entry.EndsWith(".json", StringComparison.Ordinal)) continue;
            try { if (JsonSerializer.Deserialize(text, type) is { } one) found.Add(one); }
            catch (JsonException ex) { Console.WriteLine($"[{name}] {entry} could not be read: {ex.Message}"); }
        }
        return found;
    }

    /// <summary>Null when it is not there. Throws a <see cref="JsonException"/> when it is damaged.</summary>
    public async Task<T?> ReadAsync(string id)
    {
        T? read = null;
        await InTurnAsync(async texts => read = await texts.ReadAsync(name, id + ".json") is { } text ? JsonSerializer.Deserialize(text, type) : null);
        return read;
    }

    public Task SaveAsync(string id, T one) => InTurnAsync(texts => texts.WriteAsync(name, id + ".json", JsonSerializer.Serialize(one, type)));

    public Task DeleteAsync(string id) => InTurnAsync(texts => texts.DeleteAsync(name, id + ".json"));

    async Task InTurnAsync(Func<Texts, Task> work)
    {
        await _turn.WaitAsync();
        try { await work(await Texts.PlaceAsync()); }
        finally { _turn.Release(); }
    }
}
