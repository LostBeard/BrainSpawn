namespace BrainSpawn.Web.Chat;

/// <param name="Index">Its place in the list of all messages. It never changes.</param>
/// <param name="Version">Which of the versions this is, from 1.</param>
/// <param name="Versions">Their places in the list of all messages. One, when there is only this.</param>
public sealed record ShownMessage(int Index, ChatMessage Message, int Version, IReadOnlyList<int> Versions);

/// <summary>
/// A chat with every version of its messages: an edited question and a second answer stand beside the first ones, each with what followed. Nothing is ever taken out, so a
/// message is known by its place in the list.
/// </summary>
public sealed class ChatTree
{
    readonly List<ChatMessage> _all;

    /// <param name="last">The last message to show. Null: the last of the list.</param>
    public ChatTree(IEnumerable<ChatMessage>? messages = null, int? last = null)
    {
        _all = [.. messages ?? []];
        Last = last is { } l && l >= 0 && l < _all.Count ? l : _all.Count - 1;
        Look();
    }

    public IReadOnlyList<ChatMessage> All => _all;
    /// <summary>The last message shown. -1: none is.</summary>
    public int Last { get; private set; }
    public IReadOnlyList<ShownMessage> Shown { get; private set; } = [];

    /// <summary>What a message follows. -1: it is a first message. Always an earlier one, whatever a damaged file says, so following it comes to an end.</summary>
    public int Before(int index) => _all[index].After is { } after && after >= -1 && after < index ? after : index - 1;

    /// <summary>Adds a message after another, beside those that follow it already, and shows it.</summary>
    public void Add(ChatMessage message, int after)
    {
        _all.Add(message with { After = after == _all.Count - 1 ? null : after });
        Last = _all.Count - 1;
        Look();
    }

    /// <summary>Notes something with a message. What was said stays as it is.</summary>
    public void Note(int index, Func<ChatMessage, ChatMessage> note)
    {
        _all[index] = note(_all[index]);
        Look();
    }

    /// <summary>Shows the chat up to this message.</summary>
    public void EndAt(int index)
    {
        Last = index;
        Look();
    }

    /// <summary>Shows this version, and the newest of what followed it.</summary>
    public void Show(int version)
    {
        var following = new HashSet<int> { version };
        for (var i = version + 1; i < _all.Count; i++) if (following.Contains(Before(i))) { following.Add(i); Last = i; }
        if (following.Count == 1) Last = version;
        Look();
    }

    void Look()
    {
        var versions = Enumerable.Range(0, _all.Count).GroupBy(Before).ToDictionary(g => g.Key, g => g.ToList());
        var shown = new List<ShownMessage>();
        for (var i = Last; i >= 0; i = Before(i)) shown.Add(new(i, _all[i], versions[Before(i)].IndexOf(i) + 1, versions[Before(i)]));
        shown.Reverse();
        Shown = shown;
    }
}
