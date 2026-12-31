using System.Text;
using System.Text.RegularExpressions;

namespace BrainSpawn.Brain;

/// <summary>Teaches a model to do one kind of task the user's way. The form is the open one of agentskills.io, so that skills of other programs work here and ours there. See Plans/skills.md.</summary>
/// <param name="Name">Small letters, digits and hyphens: "release-notes". It is the name of its folder, too.</param>
/// <param name="About">What it does and when to use it. The app compares questions with this.</param>
/// <param name="Text">The instructions, in Markdown.</param>
/// <param name="Other">The rest of the head of its file, line by line, as it came. It is written again, so that nothing is lost on the way through here.</param>
public sealed partial record Skill(string Name, string About, string Text, string? Other = null)
{
    public const int LongestName = 64, LongestAbout = 1024, LongestText = 100_000; // in characters. The first two are in the specification
    public const string File = "SKILL.md";

    public static bool IsName(string? name) => name is { Length: > 0 and <= LongestName } && Form().IsMatch(name);

    /// <summary>"Release Notes!" is release-notes. Empty when nothing is left of it.</summary>
    public static string NameFrom(string title)
    {
        var name = string.Join('-', NotInNames().Split(title.ToLowerInvariant()).Where(p => p.Length > 0));
        return name.Length <= LongestName ? name : name[..LongestName].TrimEnd('-');
    }

    /// <summary>"release-notes" is "Release notes", for people.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public string Title => TitleOf(Name);

    /// <summary>"release-notes" as people read it.</summary>
    public static string TitleOf(string name) => name.Length == 0 ? "" : char.ToUpperInvariant(name[0]) + name[1..].Replace('-', ' ');

    /// <exception cref="FormatException">With a sentence for the user.</exception>
    public static Skill Read(string file)
    {
        var lines = file.TrimStart('\uFEFF').ReplaceLineEndings("\n").Split('\n');
        var begin = Array.FindIndex(lines, l => l.Trim().Length > 0);
        if (begin < 0 || lines[begin].TrimEnd() != "---") throw new FormatException("A skill begins with a line of three hyphens, then its name and description. This file doesn't.");
        var end = Array.FindIndex(lines, begin + 1, l => l.TrimEnd() is "---" or "...");
        if (end < 0) throw new FormatException("The line of three hyphens after the name and description is missing.");
        var (name, about, other) = ("", "", new StringBuilder());
        for (var i = begin + 1; i < end;)
        {
            var next = i + 1; // what belongs to a line is set in, or empty
            while (next < end && (lines[next].Trim().Length == 0 || char.IsWhiteSpace(lines[next][0]))) next++;
            var (line, more) = (lines[i], lines[(i + 1)..next]);
            var colon = line.IndexOf(':');
            switch (colon < 0 ? "" : line[..colon].Trim())
            {
                case "name": name = Value(line[(colon + 1)..], more); break;
                case "description": about = Value(line[(colon + 1)..], more); break;
                default: if (line.Trim().Length > 0) other.AppendJoin('\n', lines[i..next]).Append('\n'); break;
            }
            i = next;
        }
        return Checked(new(name, about, string.Join('\n', lines[(end + 1)..]).Trim(), other.Length > 0 ? other.ToString().TrimEnd() : null));
    }

    /// <exception cref="FormatException">With a sentence for the user.</exception>
    public static Skill Checked(Skill skill)
    {
        if (skill.Name.Length == 0) throw new FormatException("The skill has no name.");
        if (!IsName(skill.Name)) throw new FormatException($"\"{(skill.Name.Length > LongestName ? skill.Name[..LongestName] + "..." : skill.Name)}\" can't be the name of a skill. Use small letters, digits and single hyphens, {LongestName} characters at most.");
        if (string.IsNullOrWhiteSpace(skill.About)) throw new FormatException("The description is missing. It says what the skill does and when to use it.");
        if (skill.About.Length > LongestAbout) throw new FormatException($"The description is too long. {LongestAbout:N0} characters fit, and it has {skill.About.Length:N0}.");
        if (string.IsNullOrWhiteSpace(skill.Text)) throw new FormatException("The skill has no instructions.");
        if (skill.Text.Length > LongestText) throw new FormatException($"The instructions are too long. {LongestText:N0} characters fit, and they have {skill.Text.Length:N0}.");
        return skill;
    }

    /// <summary>As a file, for this app and for others.</summary>
    public string Write() => $"---\nname: {Name}\ndescription: {Quoted(About)}\n{(Other is null ? "" : Other + "\n")}---\n\n{Text}\n";

    // ------------------------------------------------------------------ as much of YAML as such a head needs

    /// <param name="first">What stands behind the colon.</param>
    /// <param name="more">The lines set in below it.</param>
    static string Value(string first, string[] more)
    {
        first = first.Trim();
        if (first.Length > 0 && first[0] is '|' or '>' && first.Length <= 3) // a text in lines of its own: kept as they are, or joined
        {
            var margin = more.Where(l => l.Trim().Length > 0).Select(l => l.Length - l.TrimStart().Length).DefaultIfEmpty().Min();
            var lines = more.Select(l => l.Trim().Length == 0 ? "" : l[margin..].TrimEnd());
            return (first[0] == '|' ? string.Join('\n', lines) : string.Join('\n', string.Join('\n', lines).Split("\n\n").Select(p => p.Replace('\n', ' ')))).Trim();
        }
        var text = string.Join(' ', more.Select(l => l.Trim()).Where(l => l.Length > 0).Prepend(first)).Trim();
        if (text.Length > 1 && text[0] == '"' && Closing(text) is > 0 and var end) return Unescaped(text[1..end]);
        if (text.Length > 1 && text[0] == '\'' && text.LastIndexOf('\'') is > 0 and var last) return text[1..last].Replace("''", "'");
        return text.IndexOf(" #", StringComparison.Ordinal) is >= 0 and var comment ? text[..comment].TrimEnd() : text;
    }

    static int Closing(string text)
    {
        for (var i = 1; i < text.Length; i++)
            if (text[i] == '\\') i++;
            else if (text[i] == '"') return i;
        return -1;
    }

    static string Unescaped(string text)
    {
        var plain = new StringBuilder();
        for (var i = 0; i < text.Length; i++)
            if (text[i] != '\\' || i + 1 == text.Length) plain.Append(text[i]);
            else plain.Append(text[++i] switch { 'n' => '\n', 't' => '\t', var c => c });
        return plain.ToString();
    }

    static string Quoted(string text) => $"\"{text.Replace("\\", "\\\\").Replace("\"", "\\\"").ReplaceLineEndings("\\n").Replace("\t", "\\t")}\"";

    [GeneratedRegex(@"^[a-z0-9]+(?:-[a-z0-9]+)*\z")]
    private static partial Regex Form();

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex NotInNames();
}
