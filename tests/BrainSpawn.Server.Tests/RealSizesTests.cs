using BrainSpawn.Brain;

namespace BrainSpawn.Server.Tests;

/// <summary>Whether a model may not fit is told by what it really took, once it was loaded on that chip.</summary>
public sealed class RealSizesTests
{
    static readonly ModelInfo Model = new("a:1b", "A", "", 1_000, "a/a", "a.gguf", 10, LongestChat: 4_000);

    [Fact]
    public void A_shorter_chat_needs_less()
    {
        var sizes = new RealSizes(null, _ => { });
        Assert.Null(sizes.With(Model, "Chip", 1_000));
        sizes.Note(Model, "Chip", 50_000, 4_000);
        Assert.Equal(50_000, sizes.With(Model, "Chip", 4_000));
        Assert.Equal(20_000, sizes.With(Model, "Chip", 1_000));
        Assert.Equal(50_000, sizes.With(Model, "Chip", 9_000)); // it cannot have a longer one
        Assert.Null(sizes.With(Model, "Other chip", 1_000));
        Assert.Null(sizes.With(Model with { Bytes = 1_001 }, "Chip", 1_000)); // another file of the same name
    }

    [Fact]
    public void They_are_kept_and_a_broken_file_does_no_harm()
    {
        var file = Path.Combine(Directory.CreateTempSubdirectory("brainspawn-sizes-").FullName, "sizes.json");
        try
        {
            new RealSizes(file, _ => { }).Note(Model, "Chip", 50_000, 4_000);
            Assert.Equal(50_000, new RealSizes(file, _ => { }).With(Model, "Chip", 4_000));
            File.WriteAllText(file, "{ broken");
            var said = new List<string>();
            var after = new RealSizes(file, said.Add);
            Assert.Null(after.With(Model, "Chip", 4_000));
            Assert.Single(said);
            after.Note(Model, "Chip", 60_000, 4_000);
            Assert.Equal(60_000, new RealSizes(file, _ => { }).With(Model, "Chip", 4_000));
        }
        finally { Directory.Delete(Path.GetDirectoryName(file)!, true); }
    }
}
