namespace BrainSpawn.Brain;

/// <summary>What draws for an assistant, and keeps the picture in the library.</summary>
public interface IPictures
{
    /// <summary>The best model that draws, of those that are here and fit. If there is none, one of a connected device of the hive may be told (<see cref="ModelInfo.On"/>). Null: nothing can draw.</summary>
    Task<ModelInfo?> PainterAsync();

    /// <summary>Returns once the picture is drawn and kept. Whoever stops this stops the drawing, and does not wait until it has ended.</summary>
    Task<Creation> DrawAsync(Creation wish, CancellationToken stop);

    /// <summary>Waits until something is made that was asked for.</summary>
    /// <param name="look">Tells what is being made and what was.</param>
    /// <param name="forget">Ends it, or forgets why it has failed.</param>
    static async Task<Creation> WaitAsync(string id, Func<Task<WorkshopState>> look, Func<string, Task> forget, CancellationToken stop)
    {
        try
        {
            while (true)
            {
                var state = await look();
                if (state.Made.Find(c => c.Id == id) is { } made) return made;
                if (state.Making.Find(m => m.What.Id == id) is not { } making) throw new IOException("The user has stopped it.");
                if (making.State.Error is { } why) throw new IOException(why);
                await Task.Delay(300, stop);
            }
        }
        catch (OperationCanceledException)
        {
            _ = EndAsync(); // a large model looks only between two steps whether it was stopped. Nobody should wait for that
            throw;
        }
        catch
        {
            await forget(id);
            throw;
        }

        async Task EndAsync()
        {
            try { await forget(id); }
            catch (Exception) { } // the page or the app is closed, and the drawing with it
        }
    }
}
