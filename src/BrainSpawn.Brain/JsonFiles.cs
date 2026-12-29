using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace BrainSpawn.Brain;

/// <summary>Things of one kind in a folder, a JSON file each.</summary>
/// <param name="idOf">Names its file.</param>
/// <param name="check">Brings what was read back to what the app takes. Null when it is none.</param>
sealed class JsonFiles<T>(string folder, JsonTypeInfo<T> type, Func<T, string> idOf, Func<T?, T?> check, Action<string> log) where T : class
{
    readonly SemaphoreSlim _turn = new(1);

    /// <summary>All of them. A file that cannot be read is left alone, and told in the log.</summary>
    public async Task<List<T>> ListAsync()
    {
        var found = new List<T>();
        if (!Directory.Exists(folder)) return found;
        await _turn.WaitAsync();
        try
        {
            foreach (var file in Directory.EnumerateFiles(folder, "*.json"))
            {
                try
                {
                    await using var stream = File.OpenRead(file);
                    if (check(await JsonSerializer.DeserializeAsync(stream, type)) is { } one && idOf(one) == Path.GetFileNameWithoutExtension(file)) found.Add(one);
                    else log($"{file} is not what belongs in this folder");
                }
                catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { log($"{file} could not be read: {ex.Message}"); }
            }
        }
        finally { _turn.Release(); }
        return found;
    }

    /// <param name="one">Has been checked: its id becomes a file's name.</param>
    public async Task SaveAsync(T one)
    {
        await _turn.WaitAsync();
        try
        {
            Directory.CreateDirectory(folder);
            await WholeFile.WriteAsync(Path.Combine(folder, idOf(one) + ".json"), JsonSerializer.SerializeToUtf8Bytes(one, type));
        }
        finally { _turn.Release(); }
    }

    /// <param name="id">Has been checked, too.</param>
    public async Task DeleteAsync(string id)
    {
        await _turn.WaitAsync();
        try { await WholeFile.DeleteAsync(Path.Combine(folder, id + ".json")); }
        finally { _turn.Release(); }
    }
}
