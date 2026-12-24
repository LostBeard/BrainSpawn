using BrainSpawn.Brain;
using SpawnDev.AI;

namespace BrainSpawn.Web.Chat;

/// <summary>What assistants remember, in a browser's private storage of this site.</summary>
public sealed class BrowserMemories : IMemoryStore
{
    readonly JsonFolder<List<AiMemoryEntry>> _files = new("memories", BrainJson.Default.ListAiMemoryEntry);

    public async Task<List<AiMemoryEntry>> ReadAsync(string assistant) => Memories.Checked(await _files.ReadAsync(assistant));
    public Task WriteAsync(string assistant, List<AiMemoryEntry> entries) => entries.Count == 0 ? _files.DeleteAsync(assistant) : _files.SaveAsync(assistant, entries);
}
