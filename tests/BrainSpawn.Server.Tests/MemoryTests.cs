using System.Net;
using System.Net.Http.Json;
using BrainSpawn.Brain;
using SpawnDev.AI;

namespace BrainSpawn.Server.Tests;

/// <summary>What assistants remember: which notes are taken, which are told, and where they are kept.</summary>
public sealed class MemoryTests
{
    static AiMemoryEntry Note(string text, long time = 1, bool pinned = false) => new() { Id = Guid.NewGuid().ToString("N"), Kind = AiMemoryKind.Fact, Text = text, TimeTicks = time, Pinned = pinned };
    static string[] Texts(IEnumerable<AiMemoryEntry> entries) => [.. entries.Select(e => e.Text)];

    [Fact]
    public void Only_what_has_the_form_of_a_note_is_one()
    {
        Assert.Equal(["The user lives in Boston.", "The user has a cat."], Memories.Read("- The user lives in Boston.\nSure! Here is more:\n* The user has a cat.\nThe user asks: why?\nNONE", "", []));
        Assert.Empty(Memories.Read("NONE", "", []));
        Assert.Empty(Memories.Read("Paris is the capital of France.\n\n" + "The user " + new string('x', 300), "", []));
        // A small model says what was asked, or repeats an example. Neither is something about the user.
        Assert.Empty(Memories.Read("The user asked why the sky is blue.\nThe user is greeting me.\nThe user plays the violin.\nThe user.", "Why is the sky blue?", []));
        Assert.Equal(["The user plays the violin."], Memories.Read("The user plays the violin.", "I love my violin.", []));
        Assert.Equal(["The user's daughter Mia turns six."], Memories.Read("The user's daughter Mia turns six. What could we play? And who comes?", "", []));
        // Known already, also in other letters. And never a flood of them.
        Assert.Equal(["The user is a nurse."], Memories.Read("the user LIVES in Boston\nThe user is a nurse.\nThe user is a nurse!", "", [Note("The user lives in Boston.")]));
        Assert.Equal(3, Memories.Read("The user a d\nThe user b d\nThe user c d\nThe user d d", "", []).Count);
    }

    [Fact]
    public void A_question_for_notes_holds_the_users_words_and_no_flood_of_them()
    {
        Assert.Equal(("user", "I am Tom."), (Memories.Ask("I am Tom.")[^1].Role, Memories.Ask("I am Tom.")[^1].Content));
        Assert.True(Memories.Ask(new string('x', 100_000))[^1].Content.Length < 2000);
    }

    [Fact]
    public void All_is_told_while_there_is_room_and_then_what_matters()
    {
        Assert.Equal("", Memories.Told([], "Hello"));
        Assert.Equal(Memories.Start + "\n- First.\n- Second.", Memories.Told([Note("Second.", 2), Note("First.", 1)], "Hello"));
        var replaced = Note("Old.");
        replaced.SupersededBy = "another";
        Assert.Equal("", Memories.Told([replaced], "Old?"));

        AiMemoryEntry[] all = [Note("The user has a parrot.", 1), Note("The user is allergic to nuts.", 2, pinned: true), Note("The user likes tea.", 3), Note("The user lives in Boston.", 4), Note("The user is a nurse.", 5)];
        // In the order they were made: the pinned one, the one that is asked about, and the newest.
        Assert.Equal(["The user has a parrot.", "The user is allergic to nuts.", "The user is a nurse."], Texts(Memories.Choose(all, "What does my parrot eat?", 85)));
        Assert.Equal(5, Memories.Choose(all, "What does my parrot eat?").Count);
        Assert.True(Memories.Told([.. Enumerable.Range(1, 500).Select(i => Note($"The user has seen film number {i}.", i))], "Hi").Length < Memories.MostTold + 200);
    }

    [Fact]
    public async Task The_window_keeps_them_as_a_file_for_each_assistant()
    {
        await using var rig = await ServerRig.StartAsync();
        using var window = await rig.WindowAsync();
        window.DefaultRequestHeaders.Add("Origin", window.BaseAddress!.GetLeftPart(UriPartial.Authority)); // as a browser does
        var (anna, ben, folder) = (new string('a', 32), new string('b', 32), Path.Combine(rig.DataPath, "memories"));
        async Task<List<AiMemoryEntry>> ReadAsync(string id) => (await window.GetFromJsonAsync("/brain/memories?assistant=" + id, BrainJson.Default.ListAiMemoryEntry))!;
        async Task<HttpStatusCode> WriteAsync(string id, params AiMemoryEntry[] entries) => (await window.PutAsJsonAsync("/brain/memories?assistant=" + Uri.EscapeDataString(id), entries.ToList(), BrainJson.Default.ListAiMemoryEntry)).StatusCode;

        Assert.Empty(await ReadAsync(anna));
        Assert.False(Directory.Exists(folder)); // asking leaves nothing behind
        var pinned = Note("  The user\r\nis Zoë. ", 7, pinned: true);
        pinned.Source = "chat";
        Assert.Equal(HttpStatusCode.NoContent, await WriteAsync(anna, pinned, Note("The user likes tea.", 3), Note(" "), Note(new string('x', 900), 9)));
        Assert.Equal(HttpStatusCode.NoContent, await WriteAsync(ben, Note("The user is a nurse.")));
        var read = await ReadAsync(anna);
        Assert.Equal(["The user likes tea.", "The user is Zoë.", new string('x', Memories.LongestNote)], Texts(read));
        Assert.Equal((pinned.Id, true, "chat", 7L), (read[1].Id, read[1].Pinned, read[1].Source, read[1].TimeTicks));
        Assert.Equal(["The user is a nurse."], Texts(await ReadAsync(ben)));

        // A change says only what is different, and gets back what is there then.
        async Task<HttpResponseMessage> ChangeAsync(string id, MemoryChange change) => await window.PostAsJsonAsync("/brain/memories?assistant=" + Uri.EscapeDataString(id), change, BrainJson.Default.MemoryChange);
        var nurse = (await ReadAsync(ben))[0].Id;
        using var changed = await ChangeAsync(ben, new(Put: [Note("The user\nlives in Oslo.", 5)]));
        Assert.Equal(["The user is a nurse.", "The user lives in Oslo."], Texts((await changed.Content.ReadFromJsonAsync(BrainJson.Default.ListAiMemoryEntry))!).Order(StringComparer.Ordinal));
        using var gone = await ChangeAsync(ben, new(Gone: [nurse]));
        Assert.Equal(["The user lives in Oslo."], Texts(await ReadAsync(ben)));

        // The last one forgotten leaves no file behind.
        using var last = await ChangeAsync(ben, new(Gone: [(await ReadAsync(ben))[0].Id]));
        Assert.Equal((HttpStatusCode.OK, "[]"), (last.StatusCode, await last.Content.ReadAsStringAsync()));
        Assert.Equal([anna + ".json"], Directory.GetFiles(folder).Select(f => Path.GetFileName(f)!));

        // A damaged file is not taken for an empty one.
        await File.WriteAllTextAsync(Path.Combine(folder, ben + ".json"), "[ broken");
        using var damaged = await window.GetAsync("/brain/memories?assistant=" + ben);
        Assert.Equal((HttpStatusCode.Conflict, "The file with these notes is damaged. It was left as it is."), (damaged.StatusCode, await damaged.Content.ReadAsStringAsync()));
        using var refused = await ChangeAsync(ben, new(Put: [Note("The user likes tea.")]));
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal("[ broken", await File.ReadAllTextAsync(Path.Combine(folder, ben + ".json")));

        foreach (var id in new[] { "", "../settings", "..\\settings", "con" }) Assert.Equal((id, HttpStatusCode.BadRequest), (id, await WriteAsync(id, Note("Bad"))));
        using var nobody = await ChangeAsync("../settings", new(Put: [Note("Bad")]));
        Assert.Equal(HttpStatusCode.BadRequest, nobody.StatusCode);
        Assert.True(File.Exists(Path.Combine(rig.DataPath, "settings.json")));
        using var stranger = new HttpClient { BaseAddress = window.BaseAddress };
        Assert.Equal(HttpStatusCode.Unauthorized, (await stranger.GetAsync("/brain/memories?assistant=" + anna)).StatusCode);
    }
}
