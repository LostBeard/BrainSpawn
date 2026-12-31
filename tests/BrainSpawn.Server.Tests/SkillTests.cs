using BrainSpawn.Brain;

namespace BrainSpawn.Server.Tests;

/// <summary>The files of skills, in the form of agentskills.io.</summary>
public class SkillTests
{
    static string File(string head, string text = "Do it.") => $"---\n{head}\n---\n{text}\n";

    [Fact]
    public void A_skill_of_another_program_is_read_and_nothing_of_it_is_lost()
    {
        var skill = Skill.Read("\uFEFF---\r\nname: pdf-processing\r\ndescription: Extract PDF text, fill forms. Use when: handling PDFs.\r\nlicense: Apache-2.0\r\nmetadata:\r\n  author: example-org\r\n  version: \"1.0\"\r\n---\r\n\r\n# PDF\r\n\r\n---\r\n\r\nRead it first.\r\n");
        Assert.Equal(("pdf-processing", "Extract PDF text, fill forms. Use when: handling PDFs.", "# PDF\n\n---\n\nRead it first.", "Pdf processing"), (skill.Name, skill.About, skill.Text, skill.Title));
        Assert.Equal("license: Apache-2.0\nmetadata:\n  author: example-org\n  version: \"1.0\"", skill.Other);
        Assert.Equal(skill, Skill.Read(skill.Write()));
    }

    [Theory]
    [InlineData("description: \"With \\\"quotes\\\": and # more\" # a comment", "With \"quotes\": and # more")]
    [InlineData("description: 'It''s here' # a comment", "It's here")]
    [InlineData("description: plain # a comment", "plain")]
    [InlineData("description: C# code", "C# code")]
    [InlineData("description: one\n  two\n  three", "one two three")]
    [InlineData("description: >\n  one\n  two\n\n  three", "one two\nthree")]
    [InlineData("description: |-\n  one\n    two\n  three", "one\n  two\nthree")]
    public void The_ways_to_write_a_description_are_understood(string line, string expected)
    {
        var skill = Skill.Read(File($"name: a\n{line}"));
        Assert.Equal((expected, null), (skill.About, skill.Other));
        Assert.Equal(skill, Skill.Read(skill.Write()));
    }

    [Theory]
    [InlineData("", "begins with a line of three hyphens")]
    [InlineData("# Only a text", "begins with a line of three hyphens")]
    [InlineData("---\nname: a\ndescription: b\nDo it.", "after the name and description is missing")]
    [InlineData("---\ndescription: b\n---\nDo it.", "has no name")]
    [InlineData("---\nname: ../a\ndescription: b\n---\nDo it.", "can't be the name")]
    [InlineData("---\nname: PDF\ndescription: b\n---\nDo it.", "can't be the name")]
    [InlineData("---\nname: a--b\ndescription: b\n---\nDo it.", "can't be the name")]
    [InlineData("---\nname: a\n---\nDo it.", "description is missing")]
    [InlineData("---\nname: a\ndescription: b\n---\n \n", "no instructions")]
    public void What_is_wrong_is_said_in_words(string file, string words) => Assert.Contains(words, Assert.Throws<FormatException>(() => Skill.Read(file)).Message);

    [Fact]
    public void Its_limits_are_those_of_the_specification()
    {
        Assert.Equal(64, Skill.Read(File($"name: {new string('a', 64)}\ndescription: {new string('b', 1024)}")).Name.Length);
        Assert.Throws<FormatException>(() => Skill.Read(File($"name: {new string('a', 65)}\ndescription: b")));
        Assert.Throws<FormatException>(() => Skill.Read(File($"name: a\ndescription: {new string('b', 1025)}")));
    }

    [Theory]
    [InlineData("Release Notes!", "release-notes")]
    [InlineData("  C# & .NET  ", "c-net")]
    [InlineData("---", "")]
    [InlineData("日本語", "")]
    public void A_title_becomes_a_name(string title, string name)
    {
        Assert.Equal(name, Skill.NameFrom(title));
        Assert.Equal(name.Length > 0, Skill.IsName(Skill.NameFrom(title)));
        Assert.True(Skill.IsName(Skill.NameFrom(new string('a', 63) + " b")));
        Assert.False(Skill.IsName("a\n")); // it names a folder
    }
}
