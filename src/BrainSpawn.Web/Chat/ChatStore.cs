using System.Text.Json;
using System.Text.Json.Serialization;
using SpawnDev.SpawnJS.JSObjects;

namespace BrainSpawn.Web.Chat;

/// <param name="Role">"user" or "assistant".</param>
/// <param name="Note">How the answer was made: the model and its speed, or why it ended early.</param>
/// <param name="Thought">What the model reasoned before it answered. Models are not told of it again.</param>
/// <param name="Seconds">How long that took.</param>
/// <param name="After">The place in the list of the message this one follows, -1 for a first message. Null: the one before it in the list. See <see cref="ChatTree"/>.</param>
public sealed record ChatMessage(string Role, string Text, string? Note = null, string? Thought = null, int Seconds = 0, int? After = null);

/// <param name="Messages">In the order they were written, with every version.</param>
/// <param name="Last">The last message shown. Null: the last of the list.</param>
/// <param name="Waiting">What is still to be asked.</param>
public sealed record SavedChat(string Id, string Title, DateTime Updated, List<ChatMessage> Messages, int? Last = null, List<string>? Waiting = null);

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(SavedChat))]
sealed partial class ChatJson : JsonSerializerContext;

/// <summary>Chats, one file each, in the browser's private storage of this site. They never leave the device.</summary>
public sealed class ChatStore
{
    readonly SemaphoreSlim _turn = new(1); // saving and deleting the same chat, in the order they were asked for

    static async Task<FileSystemDirectoryHandle> FolderAsync()
    {
        using var navigator = new Navigator();
        using var storage = navigator.Storage;
        using var root = await storage.GetDirectory();
        return await root.GetDirectoryHandle("chats", true);
    }

    /// <summary>Every saved chat, newest first. A file that cannot be read is left alone and skipped.</summary>
    public async Task<List<SavedChat>> ListAsync()
    {
        var chats = new List<SavedChat>();
        using var folder = await FolderAsync();
        foreach (var (name, handle) in await folder.EntriesList())
        {
            using (handle)
            {
                if (!name.EndsWith(".json", StringComparison.Ordinal)) continue;
                try
                {
                    using var file = await folder.GetFileHandle(name);
                    using var content = await file.GetFile();
                    if (JsonSerializer.Deserialize(await content.Text(), ChatJson.Default.SavedChat) is { } chat) chats.Add(chat);
                }
                catch (JsonException ex) { Console.WriteLine($"[chats] {name} could not be read: {ex.Message}"); }
            }
        }
        return [.. chats.OrderByDescending(c => c.Updated)];
    }

    public Task SaveAsync(SavedChat chat) => InTurnAsync(async folder =>
    {
        using var file = await folder.GetFileHandle(chat.Id + ".json", true);
        using var stream = await file.CreateWritable();
        await stream.Write(JsonSerializer.Serialize(chat, ChatJson.Default.SavedChat));
        await stream.Close(); // only now is the old file replaced
    });

    public Task DeleteAsync(string id) => InTurnAsync(folder => folder.RemoveEntry(id + ".json"));

    async Task InTurnAsync(Func<FileSystemDirectoryHandle, Task> work)
    {
        await _turn.WaitAsync();
        try
        {
            using var folder = await FolderAsync();
            await work(folder);
        }
        finally { _turn.Release(); }
    }
}
