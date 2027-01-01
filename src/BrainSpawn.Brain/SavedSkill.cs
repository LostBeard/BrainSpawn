using System.IO.Compression;
using System.Text;

namespace BrainSpawn.Brain;

/// <summary>A text that came with a skill, beside its <see cref="Skill.File"/>.</summary>
/// <param name="Path">Within the folder of the skill, with "/".</param>
public sealed record SkillFile(string Path, string Text);

/// <summary>A skill as it is kept here.</summary>
/// <param name="Id">32 hexadecimal digits. Also the name of its file: "con" is a good name for a skill, but Windows allows no file of that name.</param>
/// <param name="On">It can be chosen in a chat.</param>
/// <param name="Files">What else was in its folder. Models get what fits a question (<see cref="SkillTexts"/>). Nothing in them is run.</param>
/// <param name="Left">The paths of those that are no text. They were not taken.</param>
public sealed record SavedSkill(string Id, Skill Skill, bool On = true, DateTime Updated = default, List<SkillFile>? Files = null, List<string>? Left = null)
{
    static readonly string[] Programs = [".py", ".sh", ".bash", ".js", ".mjs", ".ts", ".ps1", ".bat", ".cmd", ".rb", ".pl", ".exe", ".dll", ".so"];

    /// <summary>Something in its folder is meant to be run. That is never done here.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public bool HasScripts => (Files ?? []).Select(f => f.Path).Concat(Left ?? []).Any(IsScript);

    internal static bool IsScript(string path) => path.StartsWith("scripts/", StringComparison.OrdinalIgnoreCase) || Programs.Contains(Path.GetExtension(path).ToLowerInvariant());

    /// <summary>What another version or a curious user may have stored. Null when it is no skill.</summary>
    public static SavedSkill? Checked(SavedSkill? read)
    {
        if (read is not { Skill: { Name: not null, About: not null, Text: not null } skill } || !Assistant.IsId(read.Id)) return null;
        try { Skill.Checked(skill); }
        catch (FormatException) { return null; }
        var files = (read.Files ?? []).Where(f => f is { Path: not null, Text: not null } && SkillPack.IsPath(f.Path)).ToList();
        return read with { Files = files.Count > 0 ? files : null, Left = read.Left is { Count: > 0 } left ? [.. left.Where(l => l is not null)] : null };
    }
}

/// <summary>A skill as a question carries it. The words are kept with the question: the skill can be changed or deleted later, and the chat stays as it was.</summary>
/// <param name="Given">There was no room for all of it, and this is what the model got: the parts that fit the question best. Null: it got everything.</param>
/// <param name="Found">The app has chosen it, and not the user.</param>
/// <param name="Beside">What the model got of the texts that came with it. Null: nothing.</param>
public sealed record SkillUse(string Name, string Text, string? Given = null, bool? Found = null, List<SkillText>? Beside = null)
{
    /// <summary>What the model reads before the question.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public string Told => $"Follow these instructions for my request below{(Given is null ? "" : ". They are parts of a longer text")}:\n\n{Given ?? Text}{(Beside is { Count: > 0 } ? "\n\nThese texts belong to the instructions:\n\n" + string.Join("\n\n", Beside.Select(t => t.Told)) : "")}";

    /// <summary>As much of it as there is room for.</summary>
    /// <param name="room">In tokens.</param>
    /// <param name="texts">Those that came with it. Null: there are none, or the skill is not here any more. What an earlier model got of them stays then, if there is room.</param>
    public SkillUse In(int room, string question, SkillTexts? texts = null)
    {
        if (Gist.Tokens(Text) is var own && own <= room)
        {
            var left = room - own;
            var beside = texts is null ? (Beside?.Sum(t => t.Size) <= left ? Beside : null) : texts.Find(question, left);
            return this with { Given = null, Beside = beside is { Count: > 0 } ? beside : null };
        }
        var passages = new Passages([Text]);
        var found = passages.Find([question], room);
        // How to begin is said at the beginning, whatever the question is.
        if (passages.All is [var first, ..] && found.All(p => p.Place != first.Place) && Gist.Tokens(first.Text) + 4 is var size && size <= room) found = [first, .. passages.Find([question], room - size, new HashSet<int> { first.Place })];
        return this with { Beside = null, Given = string.Join("\n\n", found.Select(p => p.Text)) };
    }
}

/// <summary>Where the skills of this device are kept.</summary>
public interface ISkillStore
{
    /// <summary>All of them. One that cannot be read is left alone and skipped.</summary>
    Task<List<SavedSkill>> ListAsync();
    /// <summary>Adds it, or replaces the one with its id.</summary>
    Task SaveAsync(SavedSkill skill);
    Task DeleteAsync(string id);

    /// <summary>Whether this device can have skills of other programs.</summary>
    bool SeesOthers => false;

    /// <summary>The skills of other programs on this device (<see cref="SkillFolders"/>), each with an id of its own.</summary>
    Task<List<SavedSkill>> OthersAsync() => Task.FromResult<List<SavedSkill>>([]);
}

/// <summary>Skills in a folder, a JSON file each.</summary>
/// <param name="others">Where other programs have theirs. Null: in the usual places.</param>
public sealed class SkillFiles(string folder, Action<string> log, IReadOnlyList<string>? others = null) : ISkillStore
{
    public bool SeesOthers => true;
    public Task<List<SavedSkill>> OthersAsync() => Task.Run(() => SkillFolders.Read(others ?? SkillFolders.Usual, DateTime.UtcNow, log));

    readonly JsonFiles<SavedSkill> _files = new(folder, BrainJson.Default.SavedSkill, s => s.Id, SavedSkill.Checked, log);

    public Task<List<SavedSkill>> ListAsync() => _files.ListAsync();

    /// <summary>Throws an <see cref="ArgumentException"/> when it is no skill.</summary>
    public Task SaveAsync(SavedSkill skill) => _files.SaveAsync(SavedSkill.Checked(skill) ?? throw new ArgumentException("A skill needs an id, a name, a description and instructions."));

    public Task DeleteAsync(string id) => Assistant.IsId(id) ? _files.DeleteAsync(id) : Task.CompletedTask;
}

/// <summary>Skills as files that other programs use, too: a <see cref="Skill.File"/>, or a zip file with the folders of one or more. Such a file can come from anybody, so all of it is checked before anything of it is used.</summary>
public static class SkillPack
{
    public const int MostFiles = 2000, MostSkills = 100;
    public const long LargestInAll = 5_000_000;

    /// <summary>It stays within its folder, on every system.</summary>
    public static bool IsPath(string path) => path.Length is > 0 and <= 300 && !path.Contains('\\') && !path.Contains(':') && !path.Any(char.IsControl) && path.Split('/').All(p => p.Length > 0 && p.Trim(' ', '.').Length > 0);

    /// <param name="made">When.</param>
    /// <returns>Those in the file, switched off, each with an id of its own.</returns>
    /// <exception cref="FormatException">It cannot be used. The message is for the user.</exception>
    public static List<SavedSkill> Read(byte[] file, DateTime made)
    {
        if (file is not [(byte)'P', (byte)'K', 3, 4, ..])
        {
            if (file.Length > LargestInAll) throw new FormatException("This file is too large for a skill.");
            return [New(Skill.Read(TextOf(file) ?? throw new FormatException("This isn't a skill. Choose a SKILL.md or a zip file with one.")))];
        }
        try
        {
            using var zip = new ZipArchive(new MemoryStream(file), ZipArchiveMode.Read);
            var entries = zip.Entries.Where(e => !e.FullName.EndsWith('/') && !e.FullName.StartsWith("__MACOSX/", StringComparison.Ordinal) && e.Name != ".DS_Store").ToList();
            if (entries.Count > MostFiles) throw new FormatException($"There are too many files in it. {MostFiles:N0} is the most.");
            if (entries.Exists(e => !IsPath(e.FullName))) throw new FormatException("This file is damaged, or somebody made it to do harm. Nothing was imported.");
            var folders = entries.Where(e => e.Name == Skill.File).Select(e => e.FullName[..^Skill.File.Length]).OrderBy(f => f, StringComparer.Ordinal).ToList();
            if (folders.Count == 0) throw new FormatException($"There is no {Skill.File} in this file.");
            if (folders.Count > MostSkills) throw new FormatException($"There are too many skills in it. {MostSkills} is the most.");
            var (all, left) = (folders.ToDictionary(f => f, _ => (Text: (string?)null, Files: new List<SkillFile>(), Left: new List<string>())), LargestInAll);
            foreach (var entry in entries)
            {
                // A file belongs to the skill whose folder is the nearest around it.
                if (folders.Where(f => entry.FullName.StartsWith(f, StringComparison.Ordinal)).MaxBy(f => f.Length) is not { } folder) continue;
                var (path, text) = (entry.FullName[folder.Length..], TextOf(Bytes(entry)));
                if (path == Skill.File) all[folder] = all[folder] with { Text = text ?? throw new FormatException($"{entry.FullName} is not a text.") };
                else if (text is null) all[folder].Left.Add(path);
                else all[folder].Files.Add(new(path, text));
            }
            return [.. folders.Select(f =>
            {
                try { return New(Skill.Read(all[f].Text!)) with { Files = all[f].Files.Count > 0 ? all[f].Files : null, Left = all[f].Left.Count > 0 ? all[f].Left : null }; }
                catch (FormatException ex) when (folders.Count > 1) { throw new FormatException($"{f}{Skill.File}: {ex.Message}", ex); }
            })];

            // What the zip says about a size can be wrong, so what comes out is counted.
            byte[] Bytes(ZipArchiveEntry entry)
            {
                using var packed = entry.Open();
                using var whole = new MemoryStream();
                var piece = new byte[81920];
                for (int read; (read = packed.Read(piece)) > 0; whole.Write(piece, 0, read))
                    if ((left -= read) < 0) throw new FormatException("There is too much in this file for a skill.");
                return whole.ToArray();
            }
        }
        catch (InvalidDataException ex) { throw new FormatException("This zip file is damaged.", ex); }

        SavedSkill New(Skill skill) => new(Guid.NewGuid().ToString("N"), skill, false, made);
    }

    /// <summary>One that lies unpacked on the disk. What belongs to another skill within its folder is not taken.</summary>
    internal static SavedSkill ReadFolder(string folder, EnumerationOptions options, DateTime made)
    {
        var (text, files, left, size) = ((string?)null, new List<SkillFile>(), new List<string>(), 0L);
        var all = Directory.EnumerateFiles(folder, "*", options).Take(MostFiles + 1).Order(StringComparer.Ordinal).ToList();
        if (all.Count > MostFiles) throw new FormatException($"There are too many files in it. {MostFiles:N0} is the most.");
        var others = all.Where(f => Path.GetFileName(f) == Skill.File && Path.GetDirectoryName(f) != folder).Select(f => Path.GetDirectoryName(f) + Path.DirectorySeparatorChar).ToList();
        foreach (var file in all.Where(f => !others.Exists(o => f.StartsWith(o, StringComparison.Ordinal))))
        {
            if ((size += new FileInfo(file).Length) > LargestInAll) throw new FormatException("There is too much in this folder for a skill.");
            var path = Path.GetRelativePath(folder, file).Replace(Path.DirectorySeparatorChar, '/');
            if (!IsPath(path) || Path.GetFileName(path) == ".DS_Store") continue;
            var read = TextOf(File.ReadAllBytes(file));
            if (path == Skill.File) text = read;
            else if (read is null) left.Add(path);
            else files.Add(new(path, read));
        }
        return new(Guid.NewGuid().ToString("N"), Skill.Read(text ?? throw new FormatException($"Its {Skill.File} is not a text.")), false, made, files.Count > 0 ? files : null, left.Count > 0 ? left : null);
    }

    /// <summary>For other programs, and for this one elsewhere: the text alone when there is nothing beside it, otherwise the folder as a zip file.</summary>
    public static (string Name, byte[] File) Write(SavedSkill saved)
    {
        if (saved.Files is not { Count: > 0 } files) return (Skill.File, Encoding.UTF8.GetBytes(saved.Skill.Write()));
        using var whole = new MemoryStream();
        using (var zip = new ZipArchive(whole, ZipArchiveMode.Create, true))
            foreach (var (path, text) in files.Prepend(new(Skill.File, saved.Skill.Write())))
            {
                using var entry = zip.CreateEntry($"{saved.Skill.Name}/{path}").Open();
                entry.Write(Encoding.UTF8.GetBytes(text));
            }
        return (saved.Skill.Name + ".zip", whole.ToArray());
    }

    /// <summary>Null when it is none.</summary>
    static string? TextOf(byte[] file)
    {
        if (Array.IndexOf(file, (byte)0) >= 0) return null;
        try { return new UTF8Encoding(false, true).GetString(file).TrimStart('\uFEFF'); }
        catch (DecoderFallbackException) { return null; }
    }
}
