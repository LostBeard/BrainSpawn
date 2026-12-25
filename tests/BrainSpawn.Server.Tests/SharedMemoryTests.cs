using BrainSpawn.Brain;

namespace BrainSpawn.Server.Tests;

/// <summary>What the assistants know together that share their notes, and what each keeps to itself.</summary>
public sealed class SharedMemoryTests : IDisposable
{
    readonly DirectoryInfo _data = Directory.CreateTempSubdirectory("brainspawn-shared-");
    public void Dispose() => _data.Delete(recursive: true);

    static Assistant Who(string name, bool shares) => new(Guid.NewGuid().ToString("N"), name, "", new(), Learns: true, Shares: shares);

    [Fact]
    public async Task Those_that_share_know_each_others_notes_and_the_others_do_not()
    {
        var book = new MemoryBook(new MemoryFiles(_data.FullName));
        var (dot, ada, bob) = (Who("Dot", true), Who("Ada", true), Who("Bob", false));
        async Task<List<string>> KnowsAsync(Assistant who) => [.. (await book.KnownAsync(who)).Select(n => n.Text)];

        await book.AddAsync(dot.Id, ["The user likes tea."]); // from before it shared
        await book.AddAsync(MemoryBook.PlaceOf(dot), ["The user is called Zoë."], "a chat");
        await book.AddAsync(MemoryBook.PlaceOf(ada), ["The user lives in Oslo."]);
        await book.AddAsync(MemoryBook.PlaceOf(bob), ["The user has a cat."]);
        Assert.Equal(["The user likes tea.", "The user is called Zoë.", "The user lives in Oslo."], await KnowsAsync(dot));
        Assert.Equal(["The user is called Zoë.", "The user lives in Oslo."], await KnowsAsync(ada));
        Assert.Equal(["The user has a cat."], await KnowsAsync(bob));
        Assert.Equal(["The user likes tea."], await KnowsAsync(dot with { Shares = false }));

        // One of its own is given to all, with where it comes from, and is in one place then.
        var tea = Assert.Single(await book.ReadAsync(dot.Id));
        await book.PinAsync(dot.Id, tea.Id, true);
        await book.ShareAsync(dot.Id, tea.Id);
        Assert.Empty(await book.ReadAsync(dot.Id));
        Assert.Equal((tea.Id, true, tea.TimeTicks), (await book.ReadAsync(Memories.Shared)).Where(n => n.Text == tea.Text).Select(n => (n.Id, n.Pinned, n.TimeTicks)).Single());
        Assert.Equal(["The user likes tea.", "The user is called Zoë.", "The user lives in Oslo."], await KnowsAsync(ada));

        // What one knows and all know is told once.
        await book.AddAsync(ada.Id, ["the user likes tea"]);
        Assert.Equal(3, (await KnowsAsync(ada)).Count);

        await book.ForgetAllAsync(dot.Id); // it is deleted
        Assert.Equal(3, (await new MemoryBook(new MemoryFiles(_data.FullName)).KnownAsync(ada)).Count);
    }

    /// <summary>The window changes a note while a chat from another device of the hive leads to a new one: both have a book of their own, over the same files.</summary>
    [Fact]
    public async Task What_is_noted_while_the_user_changes_something_is_not_lost()
    {
        var files = new MemoryFiles(_data.FullName);
        var hive = new MemoryBook(files);
        await hive.AddAsync(Memories.Shared, ["The user likes tea.", "The user has a cat."]);
        var (tea, cat) = await hive.ReadAsync(Memories.Shared) is [var first, var second] ? (first.Id, second.Id) : default;
        var count = 0;
        var window = new MemoryBook(new Meanwhile(files, () => hive.AddAsync(Memories.Shared, [$"The user said {++count}."])));

        await window.PinAsync(Memories.Shared, tea, true);
        await window.RewriteAsync(Memories.Shared, cat, "The user has two cats.");
        await window.ForgetAsync(Memories.Shared, tea);
        await window.AddAsync(Memories.Shared, ["The user lives in Oslo."]);
        Assert.Equal(4, count);
        Assert.Equal(["The user has two cats.", "The user lives in Oslo.", "The user said 1.", "The user said 2.", "The user said 3.", "The user said 4."], (await files.ReadAsync(Memories.Shared)).Select(n => n.Text).Order(StringComparer.Ordinal));
        await window.PinAsync(Memories.Shared, tea, true); // it is gone: nothing brings it back
        Assert.DoesNotContain(await files.ReadAsync(Memories.Shared), n => n.Id == tea);
    }

    /// <summary>Something else is noted right before each change arrives.</summary>
    sealed class Meanwhile(IMemoryStore store, Func<Task> note) : IMemoryStore
    {
        public Task<List<SpawnDev.AI.AiMemoryEntry>> ReadAsync(string assistant) => store.ReadAsync(assistant);
        public async Task<List<SpawnDev.AI.AiMemoryEntry>> ChangeAsync(string assistant, MemoryChange change) { await note(); return await store.ChangeAsync(assistant, change); }
        public async Task WriteAsync(string assistant, List<SpawnDev.AI.AiMemoryEntry> entries) { await note(); await store.WriteAsync(assistant, entries); }
    }

    /// <summary>Its file would be the shared notes.</summary>
    [Fact]
    public void Nobody_takes_the_place_of_all()
    {
        Assert.Null(Assistant.Checked(Who("Dot", true) with { Id = Memories.Shared }));
        Assert.True(Assistant.Checked(Who("Dot", true))!.Shares);
    }
}
