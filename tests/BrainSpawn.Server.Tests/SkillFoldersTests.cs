using BrainSpawn.Brain;

namespace BrainSpawn.Server.Tests;

/// <summary>What other programs keep in their folders for skills.</summary>
public sealed class SkillFoldersTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "brainspawn-test-" + Guid.NewGuid().ToString("N"));
    readonly List<string> _log = [];

    void Put(string path, string text)
    {
        var file = Path.Combine(_root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text);
    }

    static string Text(string name, string about = "Does it.", string text = "Do it.") => $"---\nname: {name}\ndescription: {about}\n---\n\n{text}\n";
    List<SavedSkill> Read(params string[] folders) => SkillFolders.Read([.. folders.Select(f => Path.Combine(_root, f))], DateTime.UtcNow, _log.Add);

    [Fact]
    public void All_are_found_and_nothing_is_changed()
    {
        Put("one/tell/SKILL.md", Text("tell", "From the first folder."));
        Put("one/tell/more/list.md", "A list");
        Put("one/tell/scripts/run.py", "print(1)");
        File.WriteAllBytes(Path.Combine(_root, "one/tell/logo.png"), [1, 0, 2]);
        Put("one/team/deep/ask/SKILL.md", Text("ask"));
        Put("one/team/deep/ask/inner/other/SKILL.md", Text("other"));
        Put("one/readme.md", "No skill");
        Put("one/broken/SKILL.md", "Nothing at the top");
        Put("two/tell/SKILL.md", Text("tell", "From the second folder."));
        var before = Directory.GetFiles(_root, "*", SearchOption.AllDirectories).Order().Select(f => (f, File.GetLastWriteTimeUtc(f), new FileInfo(f).Length)).ToList();
        var found = Read("one", "two", "nowhere");
        Assert.Equal(["ask", "other", "tell"], found.Select(s => s.Skill.Name));
        var tell = found[2];
        Assert.Equal("From the first folder.", tell.Skill.About);
        Assert.Equal(["more/list.md", "scripts/run.py"], tell.Files!.Select(f => f.Path));
        Assert.Equal(["logo.png"], tell.Left!);
        Assert.True(tell.HasScripts);
        Assert.Null(found[0].Files); // what lies in the other one's folder is the other one's
        Assert.All(found, s => Assert.False(s.On));
        Assert.Contains(_log, l => l.Contains("broken"));
        Assert.Equal(before, Directory.GetFiles(_root, "*", SearchOption.AllDirectories).Order().Select(f => (f, File.GetLastWriteTimeUtc(f), new FileInfo(f).Length)));
    }

    [Fact]
    public void One_that_is_too_large_is_left_out_and_the_others_come()
    {
        Put("one/large/SKILL.md", Text("large"));
        Put("one/large/book.txt", new string('a', (int)SkillPack.LargestInAll));
        Put("one/small/SKILL.md", Text("small"));
        Assert.Equal("small", Assert.Single(Read("one")).Skill.Name);
        Assert.Contains(_log, l => l.Contains("too much in this folder"));
    }

    [Fact]
    public void A_link_is_not_followed()
    {
        Put("elsewhere/secret/SKILL.md", Text("secret"));
        Put("one/small/SKILL.md", Text("small"));
        try { Directory.CreateSymbolicLink(Path.Combine(_root, "one", "link"), Path.Combine(_root, "elsewhere")); }
        catch (IOException) { return; } // Windows allows links only to administrators and developers
        Assert.Equal("small", Assert.Single(Read("one")).Skill.Name);
    }

    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
}
