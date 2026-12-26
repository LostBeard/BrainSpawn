using BrainSpawn.Brain;

namespace BrainSpawn.Server.Tests;

/// <summary>Windows takes a graphics chip away from a program whose work takes too long. That is not to be provoked in a test: it has crashed a whole computer.</summary>
public sealed class ChipWatchTests
{
    [Fact]
    public void A_chip_that_does_not_answer_is_lost_and_nothing_is_tried_on_it_any_more()
    {
        var watch = new ChipWatch();
        watch.Check("GeForce");
        Assert.False(watch.HasLost("GeForce", () => { })); // a question failed for another reason
        watch.Check("GeForce");
        Assert.False(watch.HasLost("GeForce", () => throw new ObjectDisposedException("chip"))); // another one was chosen meanwhile
        Assert.True(watch.HasLost("GeForce", () => throw new InvalidOperationException("the launch timed out and was terminated")));
        Assert.True(watch.IsLost("GeForce"));
        Assert.True(watch.HasLost("GeForce", () => Assert.Fail("It was asked again.")));
        var said = Assert.Throws<ChipLostException>(() => watch.Check("GeForce")).Message;
        Assert.Contains("GeForce was reset", said);
        Assert.Contains("Restart BrainSpawn", said);
        Assert.False(watch.IsLost("Processor")); // that one can be chosen instead
        watch.Check("Processor");
    }
}
