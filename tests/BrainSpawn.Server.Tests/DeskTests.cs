using System.Collections.Concurrent;
using BrainSpawn.Brain;
using BrainSpawn.Hive;
using SpawnDev.AI;

namespace BrainSpawn.Server.Tests;

/// <summary>What an assistant of this device hears from another one. A script answers in the place of the model, and keeps what it was asked.</summary>
public sealed class DeskTests : IDisposable
{
    readonly DirectoryInfo _data = Directory.CreateTempSubdirectory("brainspawn-desk-");
    public void Dispose() => _data.Delete(recursive: true);

    sealed class Script(string answer) : ILender
    {
        public ConcurrentQueue<string> Asked { get; } = [];
        public Task<DeviceOffer> OfferAsync() => throw new NotSupportedException();
        public Task<DeviceWork> WorkAsync() => throw new NotSupportedException();
        public Task TakeAsync(ModelInfo model) => throw new NotSupportedException();
        public Task StopTakingAsync(ModelInfo model) => throw new NotSupportedException();
        public Task ServeAsync(string from, string method, string path, string? body, Action<AiWireFrame> onFrame, CancellationToken stop)
        {
            Asked.Enqueue(body!);
            onFrame(new() { T = "event", Data = $$"""{"message":{"role":"assistant","content":"{{answer}}"},"done":false}""" });
            onFrame(new() { T = "event", Data = """{"message":{"role":"assistant","content":""},"done":true,"done_reason":"stop"}""" });
            return Task.CompletedTask;
        }
    }

    /// <summary>A picture goes to the model as it came: the file, or the id of one that it was sent before. Anything else is refused before the model is asked.</summary>
    [Fact]
    public async Task Pictures_from_another_device_reach_the_model()
    {
        var (people, model) = (new AssistantFiles(_data.CreateSubdirectory("people").FullName, _ => { }), new Script("red"));
        var iris = new Assistant(Guid.NewGuid().ToString("N"), "Iris", "", new());
        await people.SaveAsync(iris);
        var desk = new AssistantDesk(people, new MemoryBook(new MemoryFiles(_data.CreateSubdirectory("notes").FullName)), new OwnTools(TimeProvider.System), model, _ => { });
        var offer = new DeviceOffer("A chip", true, [ModelCatalogue.Default]);
        Assert.True(Assert.Single(await desk.OfferAsync(offer)).TakesPictures);
        var (file, id) = (Convert.ToBase64String([137, 80, 78, 71, 1, 2, 3]), "sha256:" + new string('a', 64));
        Task AskAsync(params string[] pictures) => desk.AnswerAsync("A phone", new(iris.Id, "a chat", [new("user", "And this?", Pictures: [.. pictures])]), offer, _ => Task.FromResult(false), _ => { }, default);

        await AskAsync(id, file);
        using var asked = System.Text.Json.JsonDocument.Parse(Assert.Single(model.Asked));
        Assert.Equal([id, file], asked.RootElement.GetProperty("messages").EnumerateArray().Last().GetProperty("images").EnumerateArray().Select(p => p.GetString()));
        foreach (var wrong in new[] { "sha256:12", "not a picture!" })
            Assert.Equal("One of the pictures didn't arrive in one piece.", (await Assert.ThrowsAsync<IOException>(() => AskAsync(wrong))).Message);
        Assert.Single(model.Asked);
    }

    /// <summary>What an older version sends and offers still means the same.</summary>
    [Fact]
    public void An_older_device_takes_no_pictures()
    {
        var old = System.Text.Json.JsonSerializer.Deserialize("""{"assistant":"a","chat":"c","messages":[{"role":"user","text":"Hello"}]}""", DeskJson.Default.AssistantQuestion)!;
        Assert.Null(Assert.Single(old.Messages).Told().Pictures);
        Assert.False(System.Text.Json.JsonSerializer.Deserialize<LentAssistant>("""{"id":"a","name":"Ada","about":"","color":0,"model":"m"}""", new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!.TakesPictures);
        Assert.False(old.Temporary);
        Assert.DoesNotContain("pictures", System.Text.Json.JsonSerializer.Serialize(old, DeskJson.Default.AssistantQuestion));
    }

    /// <summary>From a chat that is not kept, nothing is noted here either. The same words in another chat are.</summary>
    [Fact]
    public async Task No_notes_are_taken_from_a_temporary_chat()
    {
        var (people, book, model) = (new AssistantFiles(_data.CreateSubdirectory("people").FullName, _ => { }), new MemoryBook(new MemoryFiles(_data.CreateSubdirectory("notes").FullName)), new Script("The user is a vet by trade."));
        var ada = new Assistant(Guid.NewGuid().ToString("N"), "Ada", "", new(), Learns: true);
        await people.SaveAsync(ada);
        var offer = new DeviceOffer("A chip", true, [ModelCatalogue.Default]);
        var desk = new AssistantDesk(people, book, new OwnTools(TimeProvider.System), model, _ => { }) { NotesAfter = TimeSpan.Zero };
        Assert.True(Assert.Single(await desk.OfferAsync(offer)).Forgets);
        Task AskAsync(string chat, bool temporary) => desk.AnswerAsync("A phone", new(ada.Id, chat, [new("user", "I am a vet.")], Temporary: temporary), offer, _ => Task.FromResult(false), _ => { }, default);

        await AskAsync("a temporary chat", true);
        await Task.Delay(700); // a note of the other kind is there after a few milliseconds
        Assert.Single(model.Asked); // the answer only
        Assert.Empty(await book.ReadAsync(ada.Id));

        await AskAsync("a chat", false);
        for (var until = Environment.TickCount64 + 20_000; (await book.ReadAsync(ada.Id)).Count < 1; await Task.Delay(20)) Assert.True(Environment.TickCount64 < until, "Nothing was noted.");
        Assert.All(await book.ReadAsync(ada.Id), n => Assert.Equal("a chat", n.Source));
    }

    /// <summary>A file says "I" and "my" as well. That is not about the user.</summary>
    [Fact]
    public async Task Notes_are_taken_from_the_users_own_words_and_not_from_a_file()
    {
        const string File = "The user has added the file \"diary.txt\". This is all of it:\n\nMy name is Ottokar and I live in Bergen.\n\n[End of the file]", Question = "I am a vet. Where does he live?";
        var (people, book, model) = (new AssistantFiles(_data.CreateSubdirectory("people").FullName, _ => { }), new MemoryBook(new MemoryFiles(_data.CreateSubdirectory("notes").FullName)), new Script("The user is a vet by trade."));
        var ada = new Assistant(Guid.NewGuid().ToString("N"), "Ada", "", new(), Learns: true);
        await people.SaveAsync(ada);
        await book.AddAsync(ada.Id, ["The user has a boat in Bergen.", "The user is a vet for zebras."]);
        var desk = new AssistantDesk(people, book, new OwnTools(TimeProvider.System), model, _ => { }) { NotesAfter = TimeSpan.Zero };

        await desk.AnswerAsync("A phone", new(ada.Id, "a chat", [new("user", $"{File}\n\n{Question}", Question)]), new("A chip", true, [ModelCatalogue.Default]), _ => Task.FromResult(false), _ => { }, default);
        for (var until = Environment.TickCount64 + 20_000; (await book.ReadAsync(ada.Id)).Count < 3; await Task.Delay(20)) Assert.True(Environment.TickCount64 < until, "Nothing was noted.");

        var (answered, noted) = model.Asked.ToArray() is [var first, var second] ? (first, second) : throw new InvalidOperationException($"It was asked {model.Asked.Count} times.");
        Assert.Contains("Ottokar", answered);
        Assert.Contains(Question, answered);
        Assert.DoesNotContain("Ottokar", noted);
        Assert.Contains(Question, noted);
        Assert.Contains("The user is a vet by trade.", (await book.ReadAsync(ada.Id)).Select(n => n.Text));
    }
}
