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
