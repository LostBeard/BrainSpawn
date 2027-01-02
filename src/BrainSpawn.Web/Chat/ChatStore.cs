using System.Text.Json;
using System.Text.Json.Serialization;
using BrainSpawn.Brain;

namespace BrainSpawn.Web.Chat;

/// <param name="Role">"user" or "assistant".</param>
/// <param name="Note">How the answer was made: the model and its speed, or why it ended early.</param>
/// <param name="Thought">What the model reasoned before it answered. Models are not told of it again.</param>
/// <param name="Seconds">How long that took.</param>
/// <param name="After">The place in the list of the message this one follows, -1 for a first message. Null: the one before it in the list. See <see cref="ChatTree"/>.</param>
/// <param name="Steps">The tools that were used for an answer, in their order.</param>
/// <param name="By">In a group: the id of the assistant who said it.</param>
/// <param name="Name">What that one was called then. It may have been deleted since.</param>
/// <param name="Told">What an assistant that learns was told before this answer. Null: nothing can be learned from it.</param>
/// <param name="Gist">Sentences from everything up to this message, and with it. Models get those in the place of it when the chat is too long for them.</param>
/// <param name="Read">What a question brought from the files of the chat.</param>
/// <param name="Pictures">What a question shows.</param>
/// <param name="Research">Of a question: the web is searched for it first (<see cref="Research"/>).</param>
/// <param name="Skill">Of a question: how the user wants it done.</param>
public sealed record ChatMessage(string Role, string Text, string? Note = null, string? Thought = null, int Seconds = 0, int? After = null, List<ToolStep>? Steps = null, string? By = null, string? Name = null, Told? Told = null, string? Gist = null, List<FileRead>? Read = null, List<ChatPicture>? Pictures = null, bool? Research = null, SkillUse? Skill = null);

/// <summary>What the user has asked while another answer was being written.</summary>
public sealed record WaitingQuestion(string Text, List<ChatPicture>? Pictures = null, bool Research = false, SkillUse? Skill = null);

/// <summary>What a model got besides the chat itself. Notes, tools and instructions change, and an answer is learned with those it was given with.</summary>
/// <param name="First">Who it is, and what it knows of the user.</param>
/// <param name="Tools">The names of the tools it had.</param>
/// <param name="Think">It was asked to think first.</param>
/// <param name="Cut">The answer was stopped, or broken off.</param>
/// <param name="ByUser">The user has written the answer.</param>
public sealed record Told(string First, List<string>? Tools = null, bool Think = false, string? Model = null, bool Cut = false, bool ByUser = false);

/// <summary>Several assistants in one chat.</summary>
/// <param name="Members">Their ids, in the order in which they speak.</param>
/// <param name="About">What it is about. All of them are told.</param>
public sealed record ChatGroup(List<string> Members, string About = "", string? Order = null);

/// <summary>A file that the user has added to a chat. Its text is in the <see cref="FileShelf"/>.</summary>
/// <param name="Cut">There was more in it than is kept.</param>
public sealed record AddedFile(string Id, string Name, int Pages, bool Cut = false, bool Sheets = false)
{
    /// <summary>See <see cref="TextFile.HasTables"/>.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public bool Tables => Sheets || TextFile.IsTable(Name);
}

/// <param name="Messages">In the order they were written, with every version.</param>
/// <param name="Last">The last message shown. Null: the last of the list.</param>
/// <param name="Waiting">What is still to be asked.</param>
/// <param name="Assistant">The id of the one it is with. Null: a chat with a model.</param>
/// <param name="Read">How many of its messages the assistant went through for notes.</param>
/// <param name="Group">Those it is with, when there are several. Then there is no <paramref name="Assistant"/>.</param>
/// <param name="Files">What each question is looked up in.</param>
/// <param name="WaitingPictures">What each of those that wait shows. Null: none shows anything.</param>
/// <param name="WaitingSkills">And what each of them is to be done with. Null: none has a skill.</param>
/// <param name="Weight">How many tokens the engine has counted for each one we did.</param>
/// <param name="First">In tokens, as we count them: what the model was told before the chat, with its tools.</param>
/// <param name="From">The app it was brought from. Such a chat keeps the title it had there.</param>
/// <param name="Project">The id of the one it belongs to. One that is not there any more counts as none.</param>
public sealed record SavedChat(string Id, string Title, DateTime Updated, List<ChatMessage> Messages, int? Last = null, List<string>? Waiting = null, string? Assistant = null, int Read = 0, ChatGroup? Group = null, List<AddedFile>? Files = null, List<List<ChatPicture>?>? WaitingPictures = null, double Weight = 1, int First = 0, string? Project = null, List<SkillUse?>? WaitingSkills = null, string? From = null)
{
    /// <summary>All that were shown in it, and those that wait to be.</summary>
    [JsonIgnore] public IEnumerable<ChatPicture> Pictures => Messages.SelectMany(m => m.Pictures ?? []).Concat((WaitingPictures ?? []).SelectMany(p => p ?? []));
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(SavedChat))]
[JsonSerializable(typeof(TextFile))]
[JsonSerializable(typeof(KeptMeanings))]
[JsonSerializable(typeof(Project))]
[JsonSerializable(typeof(SavedPicture))]
[JsonSerializable(typeof(List<PdfPiece>))]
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
