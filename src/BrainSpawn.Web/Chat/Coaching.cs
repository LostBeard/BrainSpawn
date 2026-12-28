using BrainSpawn.Brain;
using BrainSpawn.Web.Brain;
using BrainSpawn.Web.Services;

namespace BrainSpawn.Web.Chat;

/// <summary>What assistants learn from: the answers that the user marks in the chats. In the desktop app only.</summary>
public sealed class Coaching(DesktopClient desktop, Classroom room, BrainClient brain, MemoryBook book, IToolBox toolBox)
{
    readonly Dictionary<string, List<Mark>> _marks = [];

    public event Action? Changed;

    public bool Available => desktop.Available;

    /// <summary>As far as they have been read, the oldest first.</summary>
    public IReadOnlyList<Mark> Of(string? assistant) => assistant is not null && _marks.TryGetValue(assistant, out var marks) ? marks : [];

    /// <summary>An answer in a chat, by its place there.</summary>
    public Mark? Find(string? assistant, string chat, int at) => Of(assistant).FirstOrDefault(m => m.Chat == chat && m.At == at);

    public async Task LoadAsync(string assistant)
    {
        if (!Available) return;
        _marks[assistant] = await desktop.MarksAsync(assistant);
        Changed?.Invoke();
    }

    /// <param name="until">The chat as it is shown, up to this answer.</param>
    public async Task MarkAsync(Assistant who, string chat, IReadOnlyList<ShownMessage> until)
    {
        var told = until[^1].Message.Told ?? throw new InvalidOperationException("What the model saw before this answer is no longer known.");
        List<ToolInfo> tools = told.Tools is { Count: > 0 } names ? [.. (await toolBox.ListAsync(names)).Where(t => names.Contains(t.Name))] : [];
        if (told.Tools?.Contains(TableTool.Name) == true) throw new InvalidOperationException("This answer used a table from the chat, and that isn't supported for learning yet.");
        if (told.Tools?.Find(name => tools.TrueForAll(t => t.Name != name)) is { } gone) throw new InvalidOperationException($"This answer used the tool {gone}, which isn't available right now.");
        told = told with { First = Memories.Without(told.First, (await book.KnownAsync(who with { Shares = true })).Select(n => n.Text).ToHashSet()) }; // what was forgotten since is not to be learned. It may have shared then
        await desktop.MarkAsync(Make(who, chat, until, told, [.. tools.Select(Tools.Definition)]));
        await LoadAsync(who.Id);
    }

    /// <summary>The same words in the same order as the model got them. Of its own words, only those of this answer are to be learned.</summary>
    static Mark Make(Assistant who, string chat, IReadOnlyList<ShownMessage> until, Told told, List<string> tools)
    {
        var (shown, messages) = (until[^1], until.SkipLast(1).Select(m => m.Message).After(told.First));
        var begins = messages.Count;
        messages.AddRange((shown.Message.Steps ?? []).SelectMany(Tools.Told));
        if (told.ByUser) begins = messages.Count; // the way to a wrong answer is no example
        messages.Add(new("assistant", Mark.Written(told.Think ? shown.Message.Thought : null, shown.Message.Text)));
        return new(Guid.NewGuid().ToString("N"), who.Id, chat, shown.Index, DateTimeOffset.Now, messages)
        {
            Rewritten = told.ByUser, OnlyShown = [.. Enumerable.Range(0, begins).Where(i => messages[i].Role == "assistant")], Tools = tools.Count > 0 ? tools : null, Think = told.Think && !told.ByUser, Model = told.Model,
        };
    }

    public async Task UnmarkAsync(Mark mark)
    {
        await LoadAsync(mark.Assistant); // it has another id when a note was forgotten since
        if (Find(mark.Assistant, mark.Chat, mark.At) is { } now) await desktop.UnmarkAsync(now.Assistant, now.Id);
        await LoadAsync(mark.Assistant);
    }

    /// <summary>A chat is deleted. What was marked in it goes with it.</summary>
    public async Task ForgetChatAsync(string chat)
    {
        if (!Available) return;
        await desktop.ForgetMarksAsync(chat);
        foreach (var marks in _marks.Values) marks.RemoveAll(m => m.Chat == chat);
        Changed?.Invoke();
    }

    public async Task LearnAsync(Assistant who)
    {
        await desktop.LearnMarksAsync(who.Id, brain.Chosen.Name);
        await room.LookAsync();
    }

    /// <summary>Takes away what it has learned from answers that are deleted now.</summary>
    public async Task ForgetDeletedAsync(Assistant who)
    {
        await desktop.ForgetDeletedMarksAsync(who.Id);
        await room.LookAsync();
    }
}
