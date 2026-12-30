using System.Text;
using SpawnDev.AI;

namespace BrainSpawn.Brain;

/// <summary>Where the assistants of this device keep what they have noted, each its own.</summary>
public interface IMemoryStore
{
    /// <summary>The oldest first. Empty when there is nothing yet.</summary>
    Task<List<AiMemoryEntry>> ReadAsync(string assistant);
    /// <summary>Changes them in one go, so that what somebody else notes at the same time stays. Returns all that are there then.</summary>
    Task<List<AiMemoryEntry>> ChangeAsync(string assistant, MemoryChange change);
    /// <summary>Keeps these and no others. None: nothing is left, also of what could not be read.</summary>
    Task WriteAsync(string assistant, List<AiMemoryEntry> entries);
}

/// <summary>What is to be different in what an assistant remembers.</summary>
/// <param name="Put">New ones, and those that take the place of the ones with their ids.</param>
/// <param name="Gone">The ids of those that are forgotten.</param>
public sealed record MemoryChange(List<AiMemoryEntry>? Put = null, List<string>? Gone = null)
{
    public List<AiMemoryEntry> Of(List<AiMemoryEntry> entries)
    {
        var left = (Gone ?? []).Concat((Put ?? []).Select(p => p?.Id ?? "")).ToHashSet();
        return Memories.Checked([.. entries.Where(e => !left.Contains(e.Id)), .. Put ?? []]);
    }
}

/// <summary>What an assistant remembers of its user: how a model is asked for it, and how it is told later.</summary>
public static class Memories
{
    /// <summary>In the place of an assistant's id: the notes that all those have together that share them.</summary>
    public const string Shared = "00000000000000000000000000000000";

    /// <summary>In characters. More would be cut off, or be no note any more.</summary>
    public const int LongestNote = 200;

    /// <summary>What a model may be told of all this, in characters: about 600 tokens, which a small one still reads quickly.</summary>
    public const int MostTold = 2400;

    /// <summary>Of a message, in characters. The rest is a text to work on, not something about its writer.</summary>
    const int MostRead = 1500;

    const string Task = "You keep notes about a person. You get one message the person wrote. Note only what the person says about themselves that will still matter in a later talk: "
        + "their name, family, home, work, health, likes, plans, or how they want to be answered. Write one short sentence per note, beginning with \"The user\". "
        + "Never note a question or a task. If there is nothing to note, write only: NONE";

    /// <summary>What was said, what is noted of it, and the words that only this example has.</summary>
    static readonly (string Said, string Note, string[] Words)[] Examples =
    [
        ("I play the violin. Do you know a good piece for beginners?", "The user plays the violin.", ["violin"]),
        ("How high is Mount Everest?", "NONE", []),
        ("Don't use emojis when you answer.", "The user wants answers without emojis.", ["emoji"]),
        ("Write a limerick about rain.", "NONE", []),
        ("My brother Paul and I run a bakery in Lyon.", "The user runs a bakery in Lyon with a brother named Paul.", ["paul", "bakery", "lyon"]),
        ("Great, thank you!", "NONE", []),
    ];

    /// <summary>What a small model writes instead of NONE.</summary>
    static readonly string[] NoNotes = ["The user ask", "The user is ask", "The user want to know", "The user wants to know", "The user request", "The user thank", "The user is thank", "The user greet", "The user is greet", "The user said", "The user says", "The user wrote"];

    /// <summary>
    /// Asks a model what to note of a message. It gets the user's words only: what a model has answered may be made up, and must not become a memory.
    /// </summary>
    public static List<AiChatMessage> Ask(string said) =>
    [
        new("system", Task),
        .. Examples.SelectMany(e => new AiChatMessage[] { new("user", e.Said), new("assistant", e.Note) }),
        new("user", said.Length > MostRead ? said[..MostRead] : said),
    ];

    /// <summary>The notes in an answer to <see cref="Ask"/>, without those that are known already. Whatever has not the form that was asked for is no note.</summary>
    public static List<string> Read(string answer, string said, IEnumerable<AiMemoryEntry> known)
    {
        var (notes, have) = (new List<string>(), known.Select(k => Plain(k.Text)).ToHashSet());
        foreach (var line in answer.Split('\n'))
        {
            var note = line.Trim().TrimStart('-', '*', '•', ' ').Trim();
            while (note.EndsWith('?')) note = note.LastIndexOf(". ", StringComparison.Ordinal) is > 0 and var end ? note[..(end + 1)] : ""; // the question behind it does not belong to it
            if (note.Length > LongestNote || !note.StartsWith("The user", StringComparison.OrdinalIgnoreCase) || note.Split(' ').Length < 4) continue;
            if (NoNotes.Any(n => note.StartsWith(n, StringComparison.OrdinalIgnoreCase))) continue;
            // A small model repeats an example at times. That would be a memory of something the user never said.
            if (Examples.SelectMany(e => e.Words).Any(w => note.Contains(w, StringComparison.OrdinalIgnoreCase) && !said.Contains(w, StringComparison.OrdinalIgnoreCase))) continue;
            if (have.Add(Plain(note))) notes.Add(note);
            if (notes.Count == 3) break;
        }
        return notes;
    }

    /// <summary>What another version or a curious user may have stored, brought back to what the app takes.</summary>
    public static List<AiMemoryEntry> Checked(List<AiMemoryEntry>? read)
    {
        var (good, ids) = (new List<AiMemoryEntry>(), new HashSet<string>());
        foreach (var entry in read ?? [])
        {
            if (entry is null || string.IsNullOrWhiteSpace(entry.Text) || string.IsNullOrEmpty(entry.Id) || !ids.Add(entry.Id)) continue;
            var text = entry.Text.ReplaceLineEndings(" ").Trim();
            good.Add(Copy(entry, text.Length > LongestNote ? text[..LongestNote] : text));
        }
        return [.. good.OrderBy(e => e.TimeTicks)];
    }

    /// <summary>With other words. The library's entries can be changed, so whoever changes one works on a copy.</summary>
    public static AiMemoryEntry Copy(AiMemoryEntry entry, string? text = null) => new()
    {
        Id = entry.Id, Kind = entry.Kind, Text = text ?? entry.Text, Tags = [.. entry.Tags ?? []], Subjects = [.. entry.Subjects ?? []], Scope = entry.Scope ?? "", Source = entry.Source ?? "",
        TimeTicks = entry.TimeTicks, Importance = entry.Importance, Pinned = entry.Pinned, DerivedFrom = [.. entry.DerivedFrom ?? []], SupersededBy = entry.SupersededBy, Consolidated = entry.Consolidated,
    };

    /// <summary>What an assistant has noted itself and what all share, in the order it was noted. What is in both, once.</summary>
    public static List<AiMemoryEntry> Together(IEnumerable<AiMemoryEntry> own, IEnumerable<AiMemoryEntry> shared) => [.. own.Concat(shared).DistinctBy(e => Plain(e.Text)).OrderBy(e => e.TimeTicks)];

    static string Plain(string text) => string.Concat(text.Where(char.IsLetterOrDigit)).ToUpperInvariant();

    /// <summary>Without the second and third sentence a small model takes the notes for its own life: "I am a nurse".</summary>
    public const string Start = "These are notes about the user, the person who writes to you. They are not about you. Say \"you\" and \"your\" when you use them.";

    /// <summary>What the model is told before a chat, or nothing.</summary>
    public static string Told(IReadOnlyList<AiMemoryEntry> all, string question)
    {
        var chosen = Choose(all, question);
        if (chosen.Count == 0) return "";
        var text = new StringBuilder(Start);
        foreach (var entry in chosen) text.Append("\n- ").Append(entry.Text);
        return text.ToString();
    }

    /// <summary>Whether it is told all of them, whatever the question is.</summary>
    public static bool AllFit(IReadOnlyList<AiMemoryEntry> all) => all.Where(e => e.SupersededBy is null).Sum(Cost) <= MostTold;

    /// <summary>What a model was told, without the notes that are not among these any more.</summary>
    public static string Without(string told, IReadOnlySet<string> known)
    {
        var start = told.IndexOf(Start, StringComparison.Ordinal);
        if (start < 0) return told;
        var end = told.IndexOf("\n\n", start, StringComparison.Ordinal) is >= 0 and var next ? next : told.Length;
        var notes = told[(start + Start.Length)..end].Split("\n- ", StringSplitOptions.RemoveEmptyEntries);
        var left = notes.Where(known.Contains).ToList();
        return left.Count == notes.Length ? told
            : left.Count > 0 ? $"{told[..start]}{Start}{string.Concat(left.Select(n => "\n- " + n))}{told[end..]}"
            : (told[..start].TrimEnd() + told[end..]).Trim();
    }

    /// <summary>
    /// All of them as long as there is room. Then the pinned ones, those that share words with the question, and the newest. In the order they were made, so that a model that
    /// has read them once need not read them again as long as nothing changes.
    /// </summary>
    public static IReadOnlyList<AiMemoryEntry> Choose(IReadOnlyList<AiMemoryEntry> all, string question, int most = MostTold)
    {
        var current = all.Where(e => e.SupersededBy is null).OrderBy(e => e.TimeTicks).ToList();
        if (current.Sum(Cost) <= most) return current;
        var asked = Words(question);
        var chosen = new HashSet<AiMemoryEntry>();
        foreach (var entry in current.OrderByDescending(e => e.Pinned).ThenByDescending(e => Words(e.Text).Count(asked.Contains)).ThenByDescending(e => e.TimeTicks))
        {
            if (Cost(entry) > most) continue; // a shorter one may still fit
            most -= Cost(entry);
            chosen.Add(entry);
        }
        return [.. current.Where(chosen.Contains)];
    }

    static int Cost(AiMemoryEntry entry) => entry.Text.Length + 3;

    /// <summary>Those of three letters and more: the shorter ones are in every sentence.</summary>
    static HashSet<string> Words(string text) => [.. new string([.. text.Select(c => char.IsLetterOrDigit(c) ? char.ToLowerInvariant(c) : ' ')]).Split(' ').Where(w => w.Length > 2)];
}
