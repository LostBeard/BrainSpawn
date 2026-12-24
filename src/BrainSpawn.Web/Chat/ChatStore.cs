using System.Text.Json;
using System.Text.Json.Serialization;
using SpawnDev.SpawnJS.JSObjects;

namespace BrainSpawn.Web.Chat;

/// <param name="Role">"user" or "assistant".</param>
/// <param name="Note">How the answer was made: the model and its speed, or why it ended early.</param>
/// <param name="Thought">What the model reasoned before it answered. Models are not told of it again.</param>
/// <param name="Seconds">How long that took.</param>
public sealed record ChatMessage(string Role, string Text, string? Note = null, string? Thought = null, int Seconds = 0);

public sealed record SavedChat(string Id, string Title, DateTime Updated, List<ChatMessage> Messages);

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(SavedChat))]
sealed partial class ChatJson : JsonSerializerContext;

/// <summary>Chats, one file each, in the browser's private storage of this site. They never leave the device.</summary>
public sealed class ChatStore
{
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

    public async Task SaveAsync(SavedChat chat)
    {
        using var folder = await FolderAsync();
        using var file = await folder.GetFileHandle(chat.Id + ".json", true);
        using var stream = await file.CreateWritable();
        await stream.Write(JsonSerializer.Serialize(chat, ChatJson.Default.SavedChat));
        await stream.Close(); // only now is the old file replaced
    }

    public async Task DeleteAsync(string id)
    {
        using var folder = await FolderAsync();
        await folder.RemoveEntry(id + ".json");
    }
}
