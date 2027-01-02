namespace BrainSpawn.Brain;

/// <summary>
/// Who may use the chip. Chats may do so together, and whatever draws, films or shapes is alone. Side by side they were slower than one after the other, and could need more memory than the card has:
/// on a card of 12 GB a chat beside a picture of 1024 x 1024 had no word after 90 s, and the picture took 150 s instead of 59.
/// Whoever came first is first, so neither can be kept waiting by others who come later.
/// </summary>
public sealed class ChipTurns
{
    sealed record Waiting(bool Alone, TaskCompletionSource<IDisposable> Turn);

    readonly Lock _lock = new();
    readonly LinkedList<Waiting> _waiting = [];
    int _together;
    bool _alone;

    /// <summary>How many draw, film or shape, or wait for that.</summary>
    public int Alone { get { lock (_lock) return (_alone ? 1 : 0) + _waiting.Count(w => w.Alone); } }

    /// <summary>Somebody computes, or waits for it.</summary>
    public bool Busy { get { lock (_lock) return _alone || _together > 0 || _waiting.Count > 0; } }

    /// <summary>Waits for a turn. It is over when the result is disposed of.</summary>
    /// <param name="waits">Told true when it has to wait, and false when that is over.</param>
    public async Task<IDisposable> EnterAsync(bool alone, CancellationToken stop, Action<bool>? waits = null)
    {
        LinkedListNode<Waiting> mine;
        lock (_lock)
        {
            mine = _waiting.AddLast(new Waiting(alone, new(TaskCreationOptions.RunContinuationsAsynchronously)));
            Next();
        }
        using var gone = stop.Register(() =>
        {
            lock (_lock)
            {
                if (mine.List is null) return; // it has its turn already, and ends by itself
                _waiting.Remove(mine);
                Next(); // those behind it may have waited only for this one
            }
            mine.Value.Turn.TrySetCanceled(stop);
        });
        if (mine.Value.Turn.Task.IsCompleted) return await mine.Value.Turn.Task;
        waits?.Invoke(true);
        var turn = await mine.Value.Turn.Task;
        waits?.Invoke(false);
        return turn;
    }

    void Next()
    {
        while (_waiting.First is { } first && !_alone && (!first.Value.Alone || _together == 0))
        {
            _waiting.RemoveFirst();
            if (first.Value.Alone) _alone = true;
            else _together++;
            first.Value.Turn.SetResult(new Turn(this, first.Value.Alone));
        }
    }

    sealed class Turn(ChipTurns turns, bool alone) : IDisposable
    {
        int _over;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _over, 1) != 0) return;
            lock (turns._lock)
            {
                if (alone) turns._alone = false;
                else turns._together--;
                turns.Next();
            }
        }
    }
}
