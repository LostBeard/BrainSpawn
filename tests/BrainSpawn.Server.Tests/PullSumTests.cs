using BrainSpawn.Brain;

namespace BrainSpawn.Server.Tests;

/// <summary>A model and its part that sees are two downloads for the library, and one for the user.</summary>
public class PullSumTests
{
    static List<(long Done, long Total)> Of(bool here, long eyes, params (string? Digest, long Done, long Total)[] said) => Of(here, [eyes], said);

    static List<(long Done, long Total)> Of(bool here, long[] besides, params (string? Digest, long Done, long Total)[] said)
    {
        var told = new List<(long, long)>();
        var sum = new PullSum((done, total, _) => told.Add((done, total)), here, besides);
        foreach (var (digest, done, total) in said) sum.Take(digest, done, total);
        return told;
    }

    [Fact]
    public void Both_parts_are_counted_together() =>
        Assert.Equal([(0, 120), (60, 120), (100, 120), (100, 120), (110, 120), (120, 120)], Of(false, 20, ("model", 0, 100), ("model", 60, 100), ("model", 100, 100), ("eyes", 0, 20), ("eyes", 10, 20), ("eyes", 20, 20)));

    [Fact]
    public void Of_a_model_that_is_here_only_the_missing_part_counts() =>
        Assert.Equal([(5, 20), (20, 20)], Of(true, 20, ("model", 0, 100), ("model", 100, 100), ("eyes", 5, 20), ("eyes", 20, 20)));

    [Fact]
    public void A_model_that_cannot_see_is_counted_as_ever() =>
        Assert.Equal([(0, 100), (100, 100)], Of(false, 0, (null, 0, 100), (null, 100, 100)));

    [Fact]
    public void Three_parts_are_one_download() =>
        Assert.Equal([(100, 127), (120, 127), (120, 127), (127, 127)], Of(false, [20, 7], ("model", 100, 100), ("eyes", 20, 20), ("drafts", 0, 7), ("drafts", 7, 7)));

    [Fact]
    public void Two_missing_parts_of_a_model_that_is_here_are_one_download() =>
        Assert.Equal([(5, 27), (20, 27), (23, 27), (27, 27)], Of(true, [20, 7], ("model", 100, 100), ("eyes", 5, 20), ("eyes", 20, 20), ("drafts", 3, 7), ("drafts", 7, 7)));

    /// <summary>The library measures the file, and the size on our list could be wrong.</summary>
    [Fact]
    public void The_real_size_of_the_part_counts_once_it_is_known() =>
        Assert.Equal([(100, 120), (110, 130)], Of(false, 20, ("model", 100, 100), ("eyes", 10, 30)));
}
