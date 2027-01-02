using System.Text;
using System.Text.RegularExpressions;
using SpawnDev.AI;
using SpawnDev.AI.Server;

namespace BrainSpawn.Brain;

/// <summary>Somebody in a text that is spoken with several voices.</summary>
/// <param name="Name">As it stands before their lines.</param>
/// <param name="Voice">The id of a <see cref="NaturalVoice"/>, or of a recording in the library.</param>
public sealed record Role(string Name, string Voice);

/// <summary>A piece of it that one voice says.</summary>
public sealed record SpokenLine(string Text, string Voice);

/// <summary>
/// A conversation, a podcast or a story, in which lines begin with a name ("Ann: Good morning!"). What follows is said in that person's voice, up to the next name or an empty line; everything else
/// is the narrator's. The names before the lines are not said.
/// </summary>
public static partial class Script
{
    public const int MostRoles = 12, LongestName = 40;

    /// <summary>Between two people, in seconds.</summary>
    public const double Pause = 0.25;

    // Chat models like to write "**Ann:** Good morning!" or "- Ann: ...". An address ("https://") has no name.
    [GeneratedRegex(@"^\s*(?:[-*•]\s+)?\*{0,2}(?<name>\p{L}[\p{L}\p{M}\p{N} .'’-]{0,39}?)\s*\*{0,2}\s*:(?!//)\s*\*{0,2}\s*")] private static partial Regex Beginning();

    /// <summary>The names that lines begin with, in their order, and how often each does. They may also be something else, like "Note:", so the user decides.</summary>
    public static List<(string Name, int Lines)> Names(string text)
    {
        var found = new List<(string Name, int Lines)>();
        foreach (var line in text.Split('\n'))
        {
            if (NameOf(line) is not { } name) continue;
            var at = found.FindIndex(f => Same(f.Name, name.Name));
            if (at >= 0) found[at] = (found[at].Name, found[at].Lines + 1);
            else if (found.Count < MostRoles) found.Add((name.Name, 1));
        }
        return found;
    }

    /// <param name="narrator">The voice for what belongs to nobody.</param>
    public static List<SpokenLine> Lines(string text, IReadOnlyList<Role> cast, string narrator)
    {
        var lines = new List<(StringBuilder Text, string Voice)>();
        var voice = narrator;
        foreach (var line in text.Split('\n'))
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                if (lines.Count > 0 && lines[^1].Text.Length > 0) voice = narrator; // but after a name alone its text is still to come
                continue;
            }
            var said = line.Trim();
            if (NameOf(line) is var (name, rest) && cast.FirstOrDefault(r => Same(r.Name, name)) is { } role)
            {
                lines.Add((new(), voice = role.Voice));
                said = rest;
            }
            else if (lines.Count == 0 || lines[^1].Voice != voice) lines.Add((new(), voice));
            if (said.Length > 0) lines[^1].Text.Append(lines[^1].Text.Length > 0 ? "\n" : "").Append(said);
        }
        return [.. lines.Where(l => l.Text.Length > 0).Select(l => new SpokenLine(l.Text.ToString(), l.Voice))];
    }

    /// <summary>A voice for each of them, all different as long as there are enough, and by turns a woman's and a man's, so that they are easy to tell apart.</summary>
    public static List<Role> Suggest(IEnumerable<string> names, string narrator)
    {
        var free = NaturalVoice.All.Where(v => v.Id != narrator).GroupBy(v => v.Id[AiVoiceEngine.KokoroPrefix.Length + 1]).SelectMany(kind => kind.Select((v, i) => (Voice: v, Turn: i))).OrderBy(v => v.Turn).Select(v => v.Voice.Id).ToList();
        return [.. names.Select((name, i) => new Role(name, free[i % free.Count]))];
    }

    /// <summary>Comes from a file or another device.</summary>
    /// <param name="recordings">Their ids.</param>
    public static bool IsCast(IReadOnlyList<Role>? cast, IReadOnlyList<string> recordings) => cast is { Count: > 0 and <= MostRoles } && cast.All(r => r is { Name: { Length: > 0 and <= LongestName }, Voice: not null } && (NaturalVoice.Find(r.Voice)?.Id == r.Voice || recordings.Contains(r.Voice)))
        && cast.Select(r => r.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() == cast.Count;

    /// <summary>In letters. It may be a text to talk about.</summary>
    public const int LongestTopic = 8_000;

    /// <summary>How a chat model is asked to write one.</summary>
    /// <param name="lines">About how many.</param>
    public static List<AiChatMessage> Ask(string topic, int lines) => [new("user", $"""
        Write a friendly conversation in English between two people, Ann and Ben. Ann asks, and Ben knows a lot about the topic. It is for a podcast, so write only what they say.
        Begin each line with the name of the person who speaks, like this:
        Ann: Good morning, Ben!
        Ben: Good morning! It's nice to be here.
        Write about {lines} lines. Don't write headings, lists, sounds or stage directions.

        The topic: {topic.Trim()}
        """)];

    /// <summary>Enough for that many lines, and for a model that talks a lot.</summary>
    public static int LongestAnswer(int lines) => 80 * lines;

    /// <summary>What a model has written, without what nobody can say: marks for bold text, lines between parts, and "(laughs)" or "[music]".</summary>
    public static string Clean(string written) => string.Join('\n', written.Replace("**", "").Split('\n').Select(line => Directions().Replace(line, " ").Trim()).Where(line => line.Length == 0 || line.Any(char.IsLetterOrDigit))).Trim();

    [GeneratedRegex(@"\s*(?:\[[^\]]{1,60}\]|(?<=:\s*)\([^)]{1,60}\)|(?<=:\s*)\*[^*]{1,60}\*)\s*")] private static partial Regex Directions();

    static (string Name, string After)? NameOf(string line)
    {
        if (Beginning().Match(line) is not { Success: true } match) return null;
        var name = match.Groups["name"].Value.Trim();
        return name.Count(c => c == ' ') <= 2 ? (name, line[match.Length..].Trim()) : null; // more words are a sentence
    }

    static bool Same(string one, string other) => one.Equals(other, StringComparison.OrdinalIgnoreCase);
}
