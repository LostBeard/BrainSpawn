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

    /// <summary>Its file would be the shared notes.</summary>
    [Fact]
    public void Nobody_takes_the_place_of_all()
    {
        Assert.Null(Assistant.Checked(Who("Dot", true) with { Id = Memories.Shared }));
        Assert.True(Assistant.Checked(Who("Dot", true))!.Shares);
    }
}
