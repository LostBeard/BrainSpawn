using System.Text.Json;

namespace BrainSpawn.Brain;

/// <summary>Assistants in a folder, a JSON file each.</summary>
public sealed class AssistantFiles(string folder, Action<string> log) : IAssistantStore
{
    readonly SemaphoreSlim _turn = new(1);

    public async Task<List<Assistant>> ListAsync()
    {
        var found = new List<Assistant>();
        if (!Directory.Exists(folder)) return found;
        await _turn.WaitAsync();
        try
        {
            foreach (var file in Directory.EnumerateFiles(folder, "*.json"))
            {
                try
                {
                    await using var stream = File.OpenRead(file);
                    var assistant = Assistant.Checked(await JsonSerializer.DeserializeAsync(stream, BrainJson.Default.Assistant));
                    if (assistant?.Id == Path.GetFileNameWithoutExtension(file)) found.Add(assistant);
                    else log($"{file} is not an assistant");
                }
                catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { log($"{file} could not be read: {ex.Message}"); }
            }
        }
        finally { _turn.Release(); }
        return [.. found.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <summary>Throws an <see cref="ArgumentException"/> when it is no assistant.</summary>
    public async Task SaveAsync(Assistant assistant)
    {
        var good = Assistant.Checked(assistant) ?? throw new ArgumentException("An assistant needs an id and a name.");
        await _turn.WaitAsync();
        try
        {
            Directory.CreateDirectory(folder);
            var (file, written) = (Path.Combine(folder, good.Id + ".json"), Path.Combine(folder, good.Id + ".new"));
            await File.WriteAllBytesAsync(written, JsonSerializer.SerializeToUtf8Bytes(good, BrainJson.Default.Assistant));
            File.Move(written, file, overwrite: true); // the old one is there until the new one is complete
        }
        finally { _turn.Release(); }
    }

    public async Task DeleteAsync(string id)
    {
        if (!Assistant.IsId(id)) return;
        await _turn.WaitAsync();
        try { if (Directory.Exists(folder)) File.Delete(Path.Combine(folder, id + ".json")); }
        finally { _turn.Release(); }
    }
}
