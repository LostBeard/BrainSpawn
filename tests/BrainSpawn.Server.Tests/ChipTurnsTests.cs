using BrainSpawn.Brain;

namespace BrainSpawn.Server.Tests;

public sealed class ChipTurnsTests
{
    static readonly TimeSpan Soon = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task Chats_share_the_chip_and_a_drawing_has_it_alone()
    {
        var turns = new ChipTurns();
        var (one, two) = (await turns.EnterAsync(false, default).WaitAsync(Soon), await turns.EnterAsync(false, default).WaitAsync(Soon));
        var said = new List<bool>();
        var drawing = turns.EnterAsync(true, default, said.Add);
        Assert.Equal([true], said);
        var later = turns.EnterAsync(false, default); // it came after the drawing, so it does not go before it
        Assert.Equal(1, turns.Alone);
        one.Dispose();
        one.Dispose(); // twice is once
        await Task.Delay(50);
        Assert.False(drawing.IsCompleted || later.IsCompleted);
        two.Dispose();
        var draws = await drawing.WaitAsync(Soon);
        Assert.Equal([true, false], said);
        await Task.Delay(50);
        Assert.False(later.IsCompleted);
        Assert.Equal(1, turns.Alone);
        draws.Dispose();
        (await later.WaitAsync(Soon)).Dispose();
        Assert.Equal(0, turns.Alone);
        (await turns.EnterAsync(true, default, said.Add).WaitAsync(Soon)).Dispose(); // nobody is before it
        Assert.Equal(2, said.Count);
    }

    [Fact]
    public async Task Whoever_is_stopped_while_waiting_keeps_nobody_waiting()
    {
        var turns = new ChipTurns();
        using var stop = new CancellationTokenSource();
        var chat = await turns.EnterAsync(false, default).WaitAsync(Soon);
        var drawing = turns.EnterAsync(true, stop.Token);
        var behind = turns.EnterAsync(false, default);
        Assert.False(behind.IsCompleted);
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => drawing.WaitAsync(Soon));
        (await behind.WaitAsync(Soon)).Dispose();
        chat.Dispose();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => { using var held = await turns.EnterAsync(true, default); await turns.EnterAsync(false, stop.Token).WaitAsync(Soon); });
        (await turns.EnterAsync(true, default).WaitAsync(Soon)).Dispose();
    }
}
