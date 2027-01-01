using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using BrainSpawn.Brain;

namespace BrainSpawn.Server.Tests;

/// <summary>Skills as files for other programs, and as they are kept. A file can come from anybody, and nothing in it may do harm.</summary>
public sealed class SkillPackTests
{
    static readonly DateTime Made = new(2026, 12, 31, 12, 0, 0, DateTimeKind.Utc);
    static string Text(string name, string text = "Do it.") => $"---\nname: {name}\ndescription: What {name} is for.\n---\n\n{text}\n";

    static byte[] Zip(params (string Name, byte[] File)[] files)
    {
        using var whole = new MemoryStream();
        using (var zip = new ZipArchive(whole, ZipArchiveMode.Create, true))
            foreach (var (name, file) in files) { using var entry = zip.CreateEntry(name).Open(); entry.Write(file); }
        return whole.ToArray();
    }

    static byte[] Zip(params (string Name, string Text)[] files) => Zip([.. files.Select(f => (f.Name, Encoding.UTF8.GetBytes(f.Text)))]);
    static string WhyNot(byte[] file) => Assert.Throws<FormatException>(() => SkillPack.Read(file, Made)).Message;

    [Fact]
    public void A_text_alone_is_a_skill_and_comes_out_as_one()
    {
        var one = Assert.Single(SkillPack.Read([0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes(Text("release-notes", "Größe 😀"))], Made));
        Assert.Equal(("release-notes", "Größe 😀", false, Made), (one.Skill.Name, one.Skill.Text, one.On, one.Updated)); // it was not asked for yet
        Assert.True(Assistant.IsId(one.Id));
        var (name, file) = SkillPack.Write(one);
        Assert.Equal("SKILL.md", name);
        Assert.Equal(one.Skill, Assert.Single(SkillPack.Read(file, Made)).Skill);
    }

    [Fact]
    public void A_folder_keeps_its_texts_and_says_what_it_lacks()
    {
        var one = Assert.Single(SkillPack.Read(Zip([("pdf/SKILL.md", Encoding.UTF8.GetBytes(Text("pdf"))), ("pdf/references/forms.md", "Forms"u8.ToArray()), ("pdf/scripts/fill.py", "print(1)"u8.ToArray()), ("pdf/logo.png", [0x89, 0x50, 0, 1]), ("README.md", "Not part of it"u8.ToArray()), ("__MACOSX/pdf/SKILL.md", [0, 1]), ("pdf/empty/", [])]), Made));
        Assert.Equal([new("references/forms.md", "Forms"), new("scripts/fill.py", "print(1)")], one.Files!);
        Assert.Equal(["logo.png"], one.Left!);
        Assert.True(one.HasScripts);
        var (name, file) = SkillPack.Write(one);
        Assert.Equal("pdf.zip", name);
        var again = Assert.Single(SkillPack.Read(file, Made));
        Assert.Equal((one.Skill, true, null), (again.Skill, again.Files!.SequenceEqual(one.Files!), again.Left));
        Assert.False((one with { Files = [new("references/forms.md", "Forms")], Left = null }).HasScripts);
    }

    [Fact]
    public void A_file_can_have_several_and_each_gets_what_is_its_own()
    {
        var all = SkillPack.Read(Zip(("repo/skills/b/SKILL.md", Text("b")), ("repo/skills/b/more.md", "Of b"), ("repo/skills/a/SKILL.md", Text("a")), ("repo/skills/a/inner/SKILL.md", Text("inner")), ("repo/skills/a/inner/x.md", "Of inner")), Made);
        Assert.Equal(["a", "inner", "b"], all.Select(s => s.Skill.Name));
        Assert.Equal([null, "Of inner", "Of b"], all.Select(s => s.Files?.Single().Text));
        Assert.Equal(3, all.Select(s => s.Id).Distinct().Count());
        Assert.Contains("repo/skills/b/SKILL.md: The skill has no name", WhyNot(Zip(("repo/skills/a/SKILL.md", Text("a")), ("repo/skills/b/SKILL.md", "---\ndescription: b\n---\nDo it."))));
    }

    [Theory]
    [InlineData("../SKILL.md")]
    [InlineData("a/../../evil.md")]
    [InlineData("/etc/passwd")]
    [InlineData("a\\..\\evil.md")]
    [InlineData("C:/evil.md")]
    [InlineData("a/ /evil.md")]
    public void A_path_that_leads_out_is_refused(string path) => Assert.Contains("do harm", WhyNot(Zip(("a/SKILL.md", Text("a")), (path, "x"))));

    [Fact]
    public void What_is_no_skill_is_refused_in_words()
    {
        Assert.Contains("There is no SKILL.md", WhyNot(Zip(("a.md", "x"))));
        Assert.Contains("Choose a SKILL.md", WhyNot([1, 0, 2]));
        Assert.Contains("Choose a SKILL.md", WhyNot([0xFF, 0xFE, 0x41]));
        Assert.Contains("begins with a line of three hyphens", WhyNot("Hello"u8.ToArray()));
        Assert.Contains("damaged", WhyNot([(byte)'P', (byte)'K', 3, 4, 9, 9, 9]));
        Assert.Contains("too many files", WhyNot(Zip([("a/SKILL.md", Text("a")), .. Enumerable.Range(0, SkillPack.MostFiles).Select(i => ($"a/{i}.md", ""))])));
        Assert.Contains("too many skills", WhyNot(Zip([.. Enumerable.Range(0, SkillPack.MostSkills + 1).Select(i => ($"s{i}/SKILL.md", Text($"s{i}")))])));
        Assert.Contains("too much", WhyNot(Zip([("a/SKILL.md", Text("a")), ("a/zeros.txt", new string('0', (int)SkillPack.LargestInAll))]))); // a few kilobytes in the zip file
    }

    [Fact]
    public void A_model_gets_all_of_it_or_the_parts_that_fit()
    {
        var use = new SkillUse("a", "Be brief.");
        Assert.Equal(use, use.In(1000, "Hello"));
        Assert.Equal("Follow these instructions for my request below:\n\nBe brief.", use.Told);
        var steps = Enumerable.Range(0, 60).Select(i => $"Step {i}. {string.Concat(Enumerable.Repeat($"Word{i} is said here again. ", 24))}").ToList();
        var large = new SkillUse("a", string.Join("\n\n", steps));
        var cut = large.In(1200, "What about word41?");
        Assert.Equal(large.Text, cut.Text); // a larger model gets it all later
        Assert.InRange(Gist.Tokens(cut.Given!), 200, 1200);
        Assert.StartsWith("Step 0.", cut.Given);
        Assert.Contains("Word41", cut.Given);
        Assert.Contains("parts of a longer text", cut.Told);
        Assert.Equal(large, cut.In(1_000_000, "What about word41?"));
    }

    static SavedSkill With(params (string Path, string Text)[] files) => new(Guid.NewGuid().ToString("N"), new("a", "b", "Be brief."), Files: [.. files.Select(f => new SkillFile(f.Path, f.Text))]);
    static async Task<SkillTexts> TextsAsync(SavedSkill skill) => (await SkillTexts.OfAsync(skill, () => default))!;

    [Fact]
    public async Task The_texts_that_came_with_it_are_given_whole_when_there_is_room()
    {
        var use = new SkillUse("a", "Be brief.");
        var saved = With(("assets/letter.md", "Dear {name},\n\n    yours\n"), ("scripts/fill.py", "print(1)"), ("tools/run.sh", "echo"), ("LICENSE.txt", "MIT"), ("empty.md", " \n"));
        Assert.Equal("assets/letter.md", Assert.Single(SkillTexts.Of(saved)).Path); // programs are not run, and a licence helps nobody
        var given = use.In(1000, "Write to Ann", await TextsAsync(saved));
        Assert.Equal("Follow these instructions for my request below:\n\nBe brief.\n\nThese texts belong to the instructions:\n\n[assets/letter.md]\nDear {name},\n\n    yours", given.Told); // no word in common with the question
        Assert.Equal(given, given.In(1000, "Write to Ann")); // the skill was deleted: what it had then stays
        Assert.Null(given.In(Gist.Tokens(use.Text) + 3, "Write to Ann").Beside); // but not in a model without the room
        Assert.Null(await SkillTexts.OfAsync(With(("scripts/fill.py", "print(1)")), () => default));
    }

    [Fact]
    public async Task Of_long_texts_a_question_gets_the_passages_that_fit()
    {
        static string Rules(string about) => string.Join("\n", Enumerable.Range(0, 30).Select(i => $"Rule {i} for {about}{i}. {string.Concat(Enumerable.Repeat("Then it goes on as usual. ", 22))}"));
        var texts = await TextsAsync(With(("references/ships.md", Rules("harbour")), ("references/trains.md", Rules("station"))));
        foreach (var room in new[] { 300, 700, 1500 })
        {
            var found = texts.Find("What about station17?", room);
            Assert.InRange(found.Sum(t => t.Size), 50, room);
            var one = Assert.Single(found, t => t.Path == "references/trains.md");
            Assert.False(one.All);
            Assert.Contains("station17", one.Text);
            Assert.StartsWith("[Parts of references/trains.md]\n", one.Told);
        }
        Assert.Empty(texts.Find("Xylophone", 1500)); // nothing fits, so nothing is in the way
        Assert.Empty(texts.Find("What about station17?", 20));
        Assert.Equal(2, texts.Find("Xylophone", 1_000_000).Count(t => t.All));
    }

    [Fact]
    public async Task The_window_keeps_changes_and_deletes_them()
    {
        await using var rig = await ServerRig.StartAsync();
        using var window = await rig.WindowAsync();
        window.DefaultRequestHeaders.Add("Origin", window.BaseAddress!.GetLeftPart(UriPartial.Authority));
        Task<List<SavedSkill>?> ListAsync() => window.GetFromJsonAsync("/brain/skills", BrainJson.Default.ListSavedSkill);
        async Task<HttpStatusCode> SaveAsync(SavedSkill skill) => (await window.PutAsJsonAsync("/brain/skills", skill, BrainJson.Default.SavedSkill)).StatusCode;
        var folder = Path.Combine(rig.DataPath, "skills");
        Assert.Empty((await ListAsync())!);
        Assert.False(Directory.Exists(folder));
        var con = new SavedSkill(Guid.NewGuid().ToString("N"), new("con", "A name that Windows has for itself.", "Do it.", "license: MIT"), true, Made, [new("more.md", "More")], ["logo.png"]);
        Assert.Equal(HttpStatusCode.NoContent, await SaveAsync(con));
        var kept = Assert.Single((await ListAsync())!);
        Assert.Equal((con.Skill, con.On, con.Updated, "More", "logo.png"), (kept.Skill, kept.On, kept.Updated, kept.Files!.Single().Text, kept.Left!.Single()));
        Assert.Equal(HttpStatusCode.NoContent, await SaveAsync(con with { On = false }));
        Assert.False(Assert.Single((await ListAsync())!).On);

        foreach (var id in new[] { "", "../settings", new string('A', 32) }) Assert.Equal((id, HttpStatusCode.BadRequest), (id, await SaveAsync(con with { Id = id })));
        Assert.Equal(HttpStatusCode.BadRequest, await SaveAsync(con with { Skill = con.Skill with { Name = "../a" } }));
        await window.DeleteAsync("/brain/skills?id=" + Uri.EscapeDataString("../settings"));
        Assert.True(File.Exists(Path.Combine(rig.DataPath, "settings.json")));
        await File.WriteAllTextAsync(Path.Combine(folder, new string('b', 32) + ".json"), "{ broken");
        Assert.Single((await ListAsync())!);
        Assert.Equal(HttpStatusCode.NoContent, (await window.DeleteAsync("/brain/skills?id=" + con.Id)).StatusCode);
        Assert.Empty((await ListAsync())!);
        using var stranger = new HttpClient { BaseAddress = window.BaseAddress };
        Assert.Equal(HttpStatusCode.Unauthorized, (await stranger.GetAsync("/brain/skills")).StatusCode);
    }

    [Fact]
    public void A_stored_one_with_a_path_that_leads_out_loses_it()
    {
        var one = new SavedSkill(new string('a', 32), new("a", "b", "c"), Files: [new("../evil.md", "x"), new("good.md", "y")]);
        Assert.Equal("good.md", SavedSkill.Checked(one)!.Files!.Single().Path);
        Assert.Null(SavedSkill.Checked(one with { Skill = new("a", "", "c") }));
        Assert.Null(SavedSkill.Checked(one with { Id = "con" }));
    }
}
