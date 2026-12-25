using BrainSpawn.Brain;
using SpawnDev.AI;

namespace BrainSpawn.Web.Chat;

/// <summary>What assistants remember, in a browser's private storage of this site.</summary>
public sealed class BrowserMemories : IMemoryStore
{
    readonly JsonFolder<List<AiMemoryEntry>> _files = new("memories", BrainJson.Default.ListAiMemoryEntry);

    public async Task<List<AiMemoryEntry>> ReadAsync(string assistant) => Memories.Checked(await _files.ReadAsync(assistant));
    /// <summary>One after the other, because the page has one <see cref="MemoryBook"/>.</summary>
    public async Task<List<AiMemoryEntry>> ChangeAsync(string assistant, MemoryChange change)
    {
        var changed = change.Of(await ReadAsync(assistant));
        await WriteAsync(assistant, changed);
        return changed;
    }

    public Task WriteAsync(string assistant, List<AiMemoryEntry> entries) => entries.Count == 0 ? _files.DeleteAsync(assistant) : _files.SaveAsync(assistant, entries);
}
