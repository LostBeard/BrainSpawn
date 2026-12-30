using System.Text;
using System.Text.RegularExpressions;
using SpawnDev.AI;

namespace BrainSpawn.Brain;

/// <summary>What was said in a group.</summary>
/// <param name="By">The id of the assistant. Null: the user.</param>
/// <param name="Name">What the others call the assistant.</param>
/// <param name="Shows">The ids of the pictures that the user shows with it.</param>
public sealed record GroupLine(string? By, string? Name, string Text, IReadOnlyList<string>? Shows = null);

/// <summary>A chat with several assistants: who speaks next, what each one is told, and what of its answer is its own.</summary>
public static partial class GroupTalk
{
    public const int LongestAbout = 1000;

    const string User = "User";

    /// <summary>
    /// Who answers a message. Those named with an @, in the order of their names there; or the one it begins with, as in "Ada, what do you think?"; otherwise everyone.
    /// </summary>
    public static List<Assistant> Asked(string message, IReadOnlyList<Assistant> members) => Named(message, members) is { Count: > 0 } named ? named : [.. members];

    static List<Assistant> Named(string message, IReadOnlyList<Assistant> members)
    {
        var named = members.Select(m => (Member: m, At: At(message, "@" + m.Name))).Where(n => n.At >= 0).ToList();
        // "@Ann Marie" names Ann Marie and not Ann too: of those at the same place, the longest name counts
        if (named.Count > 0) return [.. named.GroupBy(n => n.At).OrderBy(g => g.Key).Select(g => g.MaxBy(n => n.Member.Name.Length).Member)];
        var start = message.TrimStart();
        return members.Where(m => At(start, m.Name) == 0 && start[m.Name.Length..].TrimStart() is [',' or ':' or '?' or '!', ..]).MaxBy(m => m.Name.Length) is { } first ? [first] : [];
    }

    /// <summary>What a group can be set to: everyone answers, in another order each time.</summary>
    public const string AnyOrder = "any";
    /// <summary>What a group can be set to: one of them answers each time.</summary>
    public const string OneOfThem = "one";

    /// <summary>
    /// Who speaks next. Those the user asks by name, whatever the group is set to. Otherwise <paramref name="order"/> decides: null is everyone in the order of the group.
    /// </summary>
    /// <param name="message">Null: they talk on without the user.</param>
    /// <param name="last">The id of who spoke last. Nobody comes twice in a row when there are others.</param>
    /// <param name="chance">Something at random, at least 0 and less than the number it gets.</param>
    public static List<Assistant> Next(string? message, IReadOnlyList<Assistant> members, string? order, string? last, Func<int, int> chance)
    {
        if (message is not null && Named(message, members) is { Count: > 0 } named) return named;
        if (order is not (AnyOrder or OneOfThem) || members.Count < 2) return message is null ? Round(members, last) : [.. members];
        if (order is OneOfThem && message is not null && members.Select(m => (Member: m, At: At(message, m.Name))).Where(n => n.At >= 0).ToList() is { Count: > 0 } about)
            return [about.GroupBy(n => n.At).MinBy(g => g.Key)!.MaxBy(n => n.Member.Name.Length).Member]; // the one the user speaks about has most to say
        var (left, turns) = (members.ToList(), new List<Assistant>());
        while (left.Count > 0)
        {
            var from = turns.Count == 0 && left.Where(m => m.Id != last).ToList() is { Count: > 0 } others ? others : left;
            var next = from[chance(from.Count)];
            turns.Add(next);
            left.Remove(next);
            if (order is OneOfThem) break;
        }
        return turns;
    }

    /// <summary>Where a name stands in a text as a whole word. -1: nowhere.</summary>
    static int At(string text, string name)
    {
        for (var at = 0; (at = text.IndexOf(name, at, StringComparison.CurrentCultureIgnoreCase)) >= 0; at++)
            if ((at == 0 || !char.IsLetterOrDigit(text[at - 1])) && (at + name.Length >= text.Length || !char.IsLetterOrDigit(text[at + name.Length]))) return at;
        return -1;
    }

    /// <summary>Everyone once, beginning with the one after who spoke last.</summary>
    public static List<Assistant> Round(IReadOnlyList<Assistant> members, string? last)
    {
        var after = members.ToList().FindIndex(m => m.Id == last) + 1;
        return [.. members.Skip(after), .. members.Take(after)];
    }

    /// <summary>
    /// What a model gets so that it answers as one of them: first the talk so far, then who it is, and last the user's question, alone as in any chat. Measured with a small model:
    /// with everyone's words as messages it took over the others' trades and sentences, and with the question among other text it never used its tools. The talk stands first
    /// because it is the same for all of them, so the engine has read it already for the one before.
    /// </summary>
    /// <param name="told">What this one is told of itself, what it remembers, and the rule for its tools.</param>
    /// <param name="about">What the group is about. The same for all of them.</param>
    /// <param name="gist">Sentences from what was said before these lines, when the talk is long. See <see cref="Gist"/>.</param>
    /// <param name="files">What is told of the files that the user has added.</param>
    /// <param name="sees">It can be shown pictures. They all stand with the last message, because the talk before it is one text. One that cannot is told that there are some, or it makes up what they show.</param>
    public static List<AiChatMessage> Told(Assistant who, string told, IReadOnlyList<Assistant> members, string about, IReadOnlyList<GroupLine> lines, string? gist = null, string? files = null, bool sees = false)
    {
        var asked = lines.ToList().FindLastIndex(l => l.By is null);
        if (lines.Skip(asked + 1).Any(l => l.By == who.Id)) asked = -1; // it has answered that already, and goes on with the others
        var earlier = lines.Where((_, i) => i != asked).SelectMany(l => l.Shows ?? []).Distinct().ToList();
        var now = asked < 0 ? [] : lines[asked].Shows ?? [];
        var all = earlier.Union(now).ToList();
        var talk = string.Join("\n\n", lines.Where((_, i) => i != asked).Select(l => $"{(l.By is null ? User : l.Name)}{(l.Shows is { Count: > 0 } shown ? $" ({(sees ? "shows " + Numbers(shown) : Hidden(shown.Count))})" : "")}: {l.Text.Trim()}"));
        var question = asked < 0 ? "Go on with the talk. Say something new to the others." : To(who, lines[asked].Text);
        if (sees && earlier.Count > 0) question = $"({Capital(Numbers(earlier))} {(earlier.Count == 1 ? "is" : "are")} from the talk so far.{(now.Count > 0 ? $" This question is about {Numbers(now)}." : "")})\n\n{question}";
        else if (!sees && now.Count > 0) question = $"(The user {Hidden(now.Count)}.)\n\n{question}";
        return
        [
            new("system", $"This is a group chat of the user, {Names(members)}." + (about.Trim() is { Length: > 0 } text ? $" It is about this: {text}" : "") + (files is { Length: > 0 } ? $"\n\n{files}\n\n" : "") + (gist is null ? "" : $" {Gist.Told(gist)}\n\n") + (talk.Length > 0 ? (gist is null ? " This was said so far:\n\n" : "This was said after that:\n\n") + talk : "")
                + $"\n\n---\n{told.Trim()}\n\nAnswer as {who.Name}, briefly and in your own words. Do not repeat what others said."),
            new("user", question) { Pictures = sees && all.Count > 0 ? [.. all.Select(AiChatPicture.FromId)] : null },
        ];

        string Numbers(IEnumerable<string> ids) => ids.Distinct().Select(id => all.IndexOf(id) + 1).Order().ToList() is [var one] ? $"picture {one}" : "pictures " + string.Join(", ", ids.Distinct().Select(id => all.IndexOf(id) + 1).Order());
        static string Hidden(int count) => count == 1 ? "shows a picture that you can't see" : $"shows {count} pictures that you can't see";
        static string Capital(string text) => char.ToUpperInvariant(text[0]) + text[1..];
    }

    /// <summary>A message without the name it begins with: "Ben, how much is that?" is the question how much that is.</summary>
    static string To(Assistant who, string message) => Regex.Match(message, $@"^\s*@?{Regex.Escape(who.Name)}(?![\p{{L}}\p{{N}}])\s*[,:]?\s*(?=\w)", RegexOptions.IgnoreCase) is { Success: true } name ? message[name.Length..] : message;

    static string Names(IReadOnlyList<Assistant> members) => string.Join(", ", members.Take(members.Count - 1).Select(m => m.Name)) + (members.Count > 1 ? " and " : "") + members[^1].Name;

    /// <summary>Where an engine is to end: small models write the others' answers too.</summary>
    public static string[] Ends(IReadOnlyList<Assistant> members) => [.. members.Select(m => m.Name).Append(User).Distinct().Select(n => $"\n{n}:")];

    /// <summary>What of an answer is its own: without its name in front or quotation marks around, and up to where it begins to speak for others.</summary>
    public static string Own(string answer, Assistant who, IReadOnlyList<Assistant> members)
    {
        answer = answer.TrimStart();
        if (Prefix(answer, who.Name) is > 0 and var length) answer = answer[length..].TrimStart();
        if (Turn(answer, members) is >= 0 and var end) answer = answer[..end].TrimEnd();
        return answer is ['"', _, .., '"'] && answer.Count(c => c == '"') == 2 ? answer[1..^1] : answer; // as if someone told what it says
    }

    /// <summary>Whether it has begun to write what others would say.</summary>
    public static bool SpeaksForOthers(string answer, IReadOnlyList<Assistant> members) => Turn(answer.TrimStart(), members) >= 0;

    /// <summary>Where a line begins with a name, as in "Ben:", and so someone else's turn. -1: nowhere.</summary>
    static int Turn(string text, IReadOnlyList<Assistant> members)
    {
        for (var at = text.IndexOf('\n'); at >= 0; at = text.IndexOf('\n', at + 1))
            if (members.Select(m => m.Name).Append(User).Any(n => Prefix(text[(at + 1)..], n) > 0)) return at;
        return -1;
    }

    /// <summary>The length of "Ada:" or "**Ada:**" at the start of a text. 0: it does not begin so.</summary>
    static int Prefix(string text, string name) => Regex.Match(text, $@"^[ \t]*(\*\*|__)?{Regex.Escape(name)}(\*\*|__)?[ \t]*:(\*\*|__)?", RegexOptions.IgnoreCase) is { Success: true } match ? match.Length : 0;

    /// <summary>What someone else has just said, when an answer says it again. Without that line it finds words of its own: a small model copies what it reads, also when it is told not to.</summary>
    public static GroupLine? Repeated(string answer, Assistant who, IReadOnlyList<GroupLine> lines) => lines.TakeLast(6).LastOrDefault(l => l.By is not null && l.By != who.Id && Repeats(answer, l.Text));

    /// <summary>Whether an answer says what someone else has just said. It happens with small models, sometimes with a word changed.</summary>
    public static bool Repeats(string answer, string earlier)
    {
        var (a, b) = (Words(answer), Words(earlier));
        if (a.Count == 0 || b.Count == 0) return false;
        if (a.SequenceEqual(b)) return true;
        if (Math.Min(a.Count, b.Count) < 4) return false; // "I don't know" and "I don't care" are two answers
        var (mine, theirs) = (a.ToHashSet(), b.ToHashSet());
        return mine.Count(theirs.Contains) >= 0.8 * Math.Max(mine.Count, theirs.Count);
    }

    static List<string> Words(string text) => [.. Word().Matches(text.ToLowerInvariant().Replace("'", "").Replace("\u2019", "")).Select(m => m.Value)];

    [GeneratedRegex(@"[\p{L}\p{N}]+")]
    private static partial Regex Word();
}
