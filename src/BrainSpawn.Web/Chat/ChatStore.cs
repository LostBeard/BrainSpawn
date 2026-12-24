using System.Text.Json;
using System.Text.Json.Serialization;

namespace BrainSpawn.Web.Chat;

/// <param name="Role">"user" or "assistant".</param>
/// <param name="Note">How the answer was made: the model and its speed, or why it ended early.</param>
/// <param name="Thought">What the model reasoned before it answered. Models are not told of it again.</param>
/// <param name="Seconds">How long that took.</param>
/// <param name="After">The place in the list of the message this one follows, -1 for a first message. Null: the one before it in the list. See <see cref="ChatTree"/>.</param>
/// <param name="Steps">The tools that were used for an answer, in their order.</param>
/// <param name="By">In a group: the id of the assistant who said it.</param>
/// <param name="Name">What that one was called then. It may have been deleted since.</param>
public sealed record ChatMessage(string Role, string Text, string? Note = null, string? Thought = null, int Seconds = 0, int? After = null, List<BrainSpawn.Brain.ToolStep>? Steps = null, string? By = null, string? Name = null);

/// <summary>Several assistants in one chat.</summary>
/// <param name="Members">Their ids, in the order in which they speak.</param>
/// <param name="About">What it is about. All of them are told.</param>
public sealed record ChatGroup(List<string> Members, string About = "");

/// <param name="Messages">In the order they were written, with every version.</param>
/// <param name="Last">The last message shown. Null: the last of the list.</param>
/// <param name="Waiting">What is still to be asked.</param>
/// <param name="Assistant">The id of the one it is with. Null: a chat with a model.</param>
/// <param name="Read">How many of its messages the assistant went through for notes.</param>
/// <param name="Group">Those it is with, when there are several. Then there is no <paramref name="Assistant"/>.</param>
public sealed record SavedChat(string Id, string Title, DateTime Updated, List<ChatMessage> Messages, int? Last = null, List<string>? Waiting = null, string? Assistant = null, int Read = 0, ChatGroup? Group = null);

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(SavedChat))]
sealed partial class ChatJson : JsonSerializerContext;

/// <summary>Chats, one file each, in the browser's private storage of this site. They never leave the device.</summary>
public sealed class ChatStore
{
    readonly JsonFolder<SavedChat> _files = new("chats", ChatJson.Default.SavedChat);

    /// <summary>Every saved chat, newest first. A file that cannot be read is left alone and skipped.</summary>
    public async Task<List<SavedChat>> ListAsync() => [.. (await _files.ListAsync()).OrderByDescending(c => c.Updated)];

    public Task SaveAsync(SavedChat chat) => _files.SaveAsync(chat.Id, chat);

    public Task DeleteAsync(string id) => _files.DeleteAsync(id);
}
