namespace BrainSpawn.Brain;

/// <summary>What a question got of a text that came with its skill.</summary>
/// <param name="Path">See <see cref="SkillFile.Path"/>.</param>
/// <param name="All">It is the whole text, and not parts of it.</param>
public sealed record SkillText(string Path, string Text, bool All)
{
    [System.Text.Json.Serialization.JsonIgnore] public string Told => $"[{(All ? "" : "Parts of ")}{Path}]\n{Text}";

    /// <summary>In tokens, with its name.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public int Size => Gist.Tokens(Told) + 4;
}

/// <summary>
/// The texts beside the instructions of a skill, such as a template or a list of rules. A model gets all of them when there is room, and otherwise the passages that fit the question best. All of them are
/// searched as one, so that a word that only one of them has counts more than one that is everywhere.
/// </summary>
public sealed class SkillTexts
{
    readonly List<SkillFile> _files;
    readonly Passages _passages;
    readonly List<SkillText> _whole;
    readonly int _size;

    SkillTexts(List<SkillFile> files, Passages passages)
    {
        (_files, _passages) = (files, passages);
        _whole = files.ConvertAll(f => new SkillText(f.Path, f.Text.Trim(), true)); // as it was written: in a template the spaces count
        _size = _whole.Sum(t => t.Size);
    }

    /// <summary>Those that say something about the task. Programs are not run here, and a licence helps no model.</summary>
    public static List<SkillFile> Of(SavedSkill skill)
    {
        var left = TextFile.Longest;
        return [.. (skill.Files ?? []).Where(f => !SavedSkill.IsScript(f.Path) && !IsLicence(f.Path) && !string.IsNullOrWhiteSpace(f.Text)).TakeWhile(f => (left -= f.Text.Length) >= 0)];

        static bool IsLicence(string path) => Path.GetFileNameWithoutExtension(path).ToUpperInvariant() is "LICENSE" or "LICENCE" or "COPYING" or "NOTICE";
    }

    /// <param name="pause">See <see cref="Passages.OfAsync"/>.</param>
    /// <returns>Null: there is none.</returns>
    public static async Task<SkillTexts?> OfAsync(SavedSkill skill, Func<ValueTask> pause) =>
        Of(skill) is { Count: > 0 } files ? new(files, await Passages.OfAsync(files.ConvertAll(f => f.Text), pause)) : null;

    /// <param name="room">For all of them, in tokens.</param>
    public List<SkillText> Find(string question, int room)
    {
        if (_size <= room) return _whole;
        if (!_passages.Has(question)) return []; // any other passage would only be in the way
        const int Name = 12; // the line above the passages of a file
        var found = new List<SkillText>();
        // The names take room, too, and how many there are is known only afterwards.
        for (var names = 1; names <= _files.Count; names++)
        {
            var some = _passages.Find([question], room - names * Name).GroupBy(p => Math.Max(p.Page - 1, 0)).ToList(); // a single one has no page
            found = some.ConvertAll(g => new SkillText(_files[g.Key].Path, string.Join("\n...\n", g.Select(p => p.Text)), false));
            if (found.Sum(t => t.Size) <= room) return found;
        }
        while (found.Count > 0 && found.Sum(t => t.Size) > room) found.RemoveAt(found.Count - 1);
        return found;
    }
}
