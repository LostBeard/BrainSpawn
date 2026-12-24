using System.Text.Json;
using SpawnDev.AI;

namespace BrainSpawn.Brain;

/// <summary>What assistants remember, in a folder, a JSON file for each of them.</summary>
public sealed class MemoryFiles(string folder) : IMemoryStore
{
    readonly SemaphoreSlim _turn = new(1);

    string FileOf(string assistant) => Assistant.IsId(assistant) ? Path.Combine(folder, assistant + ".json") : throw new ArgumentException("That is not the id of an assistant.");

    /// <summary>Throws a <see cref="JsonException"/> when the file is damaged: the caller must not write over it then.</summary>
    public async Task<List<AiMemoryEntry>> ReadAsync(string assistant)
    {
        var file = FileOf(assistant);
        await _turn.WaitAsync();
        try
        {
            if (!File.Exists(file)) return [];
            await using var stream = File.OpenRead(file);
            return Memories.Checked(await JsonSerializer.DeserializeAsync(stream, BrainJson.Default.ListAiMemoryEntry));
        }
        finally { _turn.Release(); }
    }

    public async Task WriteAsync(string assistant, List<AiMemoryEntry> entries)
    {
        var (file, good) = (FileOf(assistant), Memories.Checked(entries));
        await _turn.WaitAsync();
        try
        {
            if (good.Count == 0) { if (File.Exists(file)) File.Delete(file); return; }
            Directory.CreateDirectory(folder);
            var written = Path.ChangeExtension(file, ".new");
            await File.WriteAllBytesAsync(written, JsonSerializer.SerializeToUtf8Bytes(good, BrainJson.Default.ListAiMemoryEntry));
            File.Move(written, file, overwrite: true); // the old one is there until the new one is complete
        }
        finally { _turn.Release(); }
    }
}
