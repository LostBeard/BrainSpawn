namespace BrainSpawn.Brain;

/// <summary>The folders in which other programs keep their skills. They are read when the user asks for it, and never changed.</summary>
public static class SkillFolders
{
    const int Deepest = 5; // some programs sort them into folders
    const long MostLetters = 50_000_000; // of all together: they go to the window at once

    /// <summary>Those that several programs share.</summary>
    public static IReadOnlyList<string> Usual { get; } = [.. new[] { ".agents", ".claude" }.Select(f => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), f, "skills"))];

    /// <summary>All that are in there, in the order of their names. One that can't be used is left out. Of two with the same name the first counts.</summary>
    /// <param name="made">When.</param>
    public static List<SavedSkill> Read(IReadOnlyList<string> folders, DateTime made, Action<string> log, CancellationToken stop = default)
    {
        // A link could lead anywhere, and round in circles.
        var (all, letters, options) = (new List<SavedSkill>(), 0L, new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = Deepest, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint });
        foreach (var root in folders.Where(Directory.Exists))
            foreach (var file in Directory.EnumerateFiles(root, Skill.File, options).Order(StringComparer.Ordinal))
            {
                stop.ThrowIfCancellationRequested();
                if (all.Count >= SkillPack.MostSkills || letters > MostLetters) return Sorted();
                try
                {
                    var one = SkillPack.ReadFolder(Path.GetDirectoryName(file)!, options, made);
                    if (all.Exists(s => s.Skill.Name == one.Skill.Name)) continue;
                    all.Add(one);
                    letters += one.Skill.Text.Length + (one.Files ?? []).Sum(f => (long)f.Text.Length);
                }
                catch (Exception ex) when (ex is FormatException or IOException or UnauthorizedAccessException) { log($"the skill in {Path.GetDirectoryName(file)} was left out: {ex.Message}"); }
            }
        return Sorted();

        List<SavedSkill> Sorted() => [.. all.OrderBy(s => s.Skill.Name, StringComparer.Ordinal)];
    }
}
