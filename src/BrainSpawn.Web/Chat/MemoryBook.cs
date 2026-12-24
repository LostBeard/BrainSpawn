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

/// <summary>What the assistants of this device remember, as the app shows and tells it.</summary>
public sealed class MemoryBook(IMemoryStore store)
{
    readonly Dictionary<string, List<AiMemoryEntry>> _read = [];
    readonly SemaphoreSlim _turn = new(1); // a change reads, changes and writes

    public event Action? Changed;

    /// <summary>What has been read so far, the oldest first.</summary>
    public IReadOnlyList<AiMemoryEntry> Of(string? assistant) => assistant is not null && _read.TryGetValue(assistant, out var entries) ? entries : [];

    public async Task<IReadOnlyList<AiMemoryEntry>> ReadAsync(string assistant)
    {
        if (_read.TryGetValue(assistant, out var known)) return known;
        var entries = await store.ReadAsync(assistant);
        if (!_read.TryAdd(assistant, entries)) return _read[assistant];
        Changed?.Invoke();
        return entries;
    }

    /// <summary>Returns the ids of the new ones.</summary>
    /// <param name="source">The chat it comes from. Empty: the user wrote it.</param>
    public async Task<List<string>> AddAsync(string assistant, IEnumerable<string> notes, string source = "")
    {
        var now = DateTime.UtcNow.Ticks;
        List<AiMemoryEntry> added = [.. notes.Select((note, i) => new AiMemoryEntry { Id = Guid.NewGuid().ToString("N"), Kind = AiMemoryKind.Fact, Text = note.Trim(), Source = source, TimeTicks = now + i })];
        await ChangeAsync(assistant, entries => [.. entries, .. added]);
        return [.. added.Select(e => e.Id)];
    }

    public Task ForgetAsync(string assistant, string id) => ChangeAsync(assistant, entries => [.. entries.Where(e => e.Id != id)]);

    /// <summary>Also what could not be read.</summary>
    public async Task ForgetAllAsync(string assistant)
    {
        await _turn.WaitAsync();
        try
        {
            await store.WriteAsync(assistant, []);
            _read[assistant] = [];
        }
        finally { _turn.Release(); }
        Changed?.Invoke();
    }

    /// <summary>From then on it is the user's own note, and no longer one from a chat.</summary>
    public Task RewriteAsync(string assistant, string id, string text) => ReplaceAsync(assistant, id, e => (e.Text, e.Source) = (text.Trim(), ""));

    public Task PinAsync(string assistant, string id, bool pinned) => ReplaceAsync(assistant, id, e => e.Pinned = pinned);

    Task ReplaceAsync(string assistant, string id, Action<AiMemoryEntry> change) => ChangeAsync(assistant, entries =>
    {
        var copy = entries.Select(e => Memories.Copy(e)).ToList(); // the old ones stay as they are when the new ones cannot be stored
        if (copy.Find(e => e.Id == id) is { } entry) change(entry);
        return copy;
    });

    async Task ChangeAsync(string assistant, Func<IReadOnlyList<AiMemoryEntry>, List<AiMemoryEntry>> change)
    {
        await _turn.WaitAsync();
        try
        {
            var changed = change(await ReadAsync(assistant));
            await store.WriteAsync(assistant, changed);
            _read[assistant] = changed;
        }
        finally { _turn.Release(); }
        Changed?.Invoke();
    }
}
