using System.Collections.Concurrent;
using SpawnDev.AI;

namespace BrainSpawn.Brain;

/// <summary>What the assistants of this device remember, as the app shows and tells it.</summary>
public sealed class MemoryBook(IMemoryStore store)
{
    readonly ConcurrentDictionary<string, List<AiMemoryEntry>> _read = [];
    readonly SemaphoreSlim _turn = new(1); // two changes of the same note one after the other

    public event Action? Changed;

    /// <summary>What has been read so far, the oldest first.</summary>
    public IReadOnlyList<AiMemoryEntry> Of(string? assistant) => assistant is not null && _read.TryGetValue(assistant, out var entries) ? entries : [];

    /// <summary>What is in the store now: another device of the hive may have talked with it since the last look.</summary>
    public async Task<IReadOnlyList<AiMemoryEntry>> ReadAsync(string assistant)
    {
        var before = Of(assistant);
        List<AiMemoryEntry> entries;
        await _turn.WaitAsync();
        try { entries = _read[assistant] = await store.ReadAsync(assistant); }
        finally { _turn.Release(); }
        if (!entries.Select(Shown).SequenceEqual(before.Select(Shown))) Changed?.Invoke();
        return entries;
        static (string, string, bool) Shown(AiMemoryEntry entry) => (entry.Id, entry.Text, entry.Pinned);
    }

    /// <summary>All that an assistant is told: its own notes, and those of all when it shares.</summary>
    public async Task<IReadOnlyList<AiMemoryEntry>> KnownAsync(Assistant who) =>
        who.Shares ? Memories.Together(await ReadAsync(who.Id), await ReadAsync(Memories.Shared)) : await ReadAsync(who.Id);

    /// <summary>Where what an assistant notes is kept.</summary>
    public static string PlaceOf(Assistant who) => who.Shares ? Memories.Shared : who.Id;

    /// <summary>Returns the ids of the new ones.</summary>
    /// <param name="source">The chat it comes from. Empty: the user wrote it.</param>
    public async Task<List<string>> AddAsync(string assistant, IEnumerable<string> notes, string source = "")
    {
        var now = DateTime.UtcNow.Ticks;
        List<AiMemoryEntry> added = [.. notes.Select((note, i) => new AiMemoryEntry { Id = Guid.NewGuid().ToString("N"), Kind = AiMemoryKind.Fact, Text = note.Trim(), Source = source, TimeTicks = now + i })];
        await ChangeAsync(assistant, new MemoryChange(Put: added));
        return [.. added.Select(e => e.Id)];
    }

    public Task ForgetAsync(string assistant, string id) => ChangeAsync(assistant, new MemoryChange(Gone: [id]));

    /// <summary>From then on it is a note of all that share theirs.</summary>
    public async Task ShareAsync(string assistant, string id)
    {
        if ((await ReadAsync(assistant)).FirstOrDefault(e => e.Id == id) is not { } entry) return;
        await ChangeAsync(Memories.Shared, new MemoryChange(Put: [entry]));
        await ForgetAsync(assistant, id); // only now: it is never in neither of them
    }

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

    Task ReplaceAsync(string assistant, string id, Action<AiMemoryEntry> change) => ChangeAsync(assistant, async () =>
    {
        if ((await store.ReadAsync(assistant)).Find(e => e.Id == id) is not { } entry) return null;
        entry = Memories.Copy(entry); // the old one stays as it is when the new one cannot be stored
        change(entry);
        return new(Put: [entry]);
    });

    Task ChangeAsync(string assistant, MemoryChange change) => ChangeAsync(assistant, () => Task.FromResult<MemoryChange?>(change));

    async Task ChangeAsync(string assistant, Func<Task<MemoryChange?>> what)
    {
        await _turn.WaitAsync();
        try
        {
            if (await what() is { } change) _read[assistant] = await store.ChangeAsync(assistant, change);
        }
        finally { _turn.Release(); }
        Changed?.Invoke();
    }
}
