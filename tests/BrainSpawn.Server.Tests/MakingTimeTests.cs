using BrainSpawn.Brain;

namespace BrainSpawn.Server.Tests;

/// <summary>How long a picture, a video or a 3D object takes, as it is said beside the model.</summary>
public sealed class MakingTimeTests
{
    static readonly ModelInfo Klein = ModelCatalogue.Painters[0];

    static Creation Picture(double took, int minutesAgo, int side = 512, string? on = null) =>
        Creation.Draw("A fox", Klein.Name, side, side) with { Took = took, On = on, At = DateTimeOffset.Now.AddMinutes(-minutesAgo) };

    [Fact]
    public void Before_the_first_one_the_measured_card_is_named_and_nothing_is_guessed()
    {
        Assert.Equal("Made a 1024 x 1024 picture in about a minute on a GeForce RTX 2060 with 12 GB of memory", MakingTime.Of(Klein, null));
        Assert.EndsWith(", in the desktop app", MakingTime.Of(Klein, [], page: true));
        Assert.All(new[] { ModelCatalogue.Painters[1], ModelCatalogue.ForVideo, ModelCatalogue.ForObjects }, m => Assert.Contains("RTX 2060", MakingTime.Of(m, [])));
        Assert.All(ModelCatalogue.All.Concat([ModelCatalogue.ForSpeaking, ModelCatalogue.ForListening, ModelCatalogue.ForSearch]), m => Assert.Null(MakingTime.Of(m, [])));
    }

    [Fact]
    public void What_this_device_did_counts_more_than_what_was_measured_elsewhere()
    {
        Assert.Equal("Made a 512 x 512 picture in about 40 seconds on this device", MakingTime.Of(Klein, [Picture(300, 1), Picture(41, 5), Picture(9, 9, side: 256)])); // of those like the newest one the quickest
        Assert.Contains("RTX 2060", MakingTime.Of(Klein, [Picture(5, 1, on: new string('a', 64)), Picture(0, 2)])); // another device made it, or it is from before times were kept
        var turbo = ModelCatalogue.Painters[1]; // its time says nothing about another model, not even for a picture of the same size
        Creation[] both = [Creation.Draw("A boat", turbo.Name, 512, 512) with { Took = 19.3, At = DateTimeOffset.Now }, Picture(0, 600)];
        Assert.Equal("Made a 512 x 512 picture in about 20 seconds on this device", MakingTime.Of(turbo, both));
        Assert.Equal("Made a 1024 x 1024 picture in about a minute on a GeForce RTX 2060 with 12 GB of memory", MakingTime.Of(Klein, both));
        var film = Creation.Film("A boat", 704, 480, 2, null) with { Took = 200 };
        Assert.Equal("Made a 2-second video in about 3 minutes on this device", MakingTime.Of(ModelCatalogue.ForVideo, [film]));
        Assert.Equal(0, Creation.Wish(film).Took);
    }

    [Theory]
    [InlineData(1.2, "a few seconds")]
    [InlineData(8, "about 10 seconds")]
    [InlineData(52, "about 50 seconds")]
    [InlineData(53, "about a minute")]
    [InlineData(90, "about 2 minutes")]
    [InlineData(5399, "about 90 minutes")]
    [InlineData(5400, "about 2 hours")]
    public void Times_are_said_as_people_say_them(double seconds, string words) => Assert.Equal(words, MakingTime.InWords(seconds));
}
