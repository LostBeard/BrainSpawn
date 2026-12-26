namespace BrainSpawn.Brain;

/// <summary>The driver of a chip was reset, and this process cannot use the chip any more.</summary>
public sealed class ChipLostException(string chip, Exception? cause = null) : Exception($"The driver of the graphics chip {chip} was reset, and BrainSpawn cannot use the chip any more. Restart BrainSpawn, "
    + "and ask again. If it happens again with the same model, choose a smaller one or a shorter chat.", cause);

/// <summary>
/// Notices when a chip is lost. Windows resets a graphics driver when one piece of work takes longer than 2 seconds, and other programs and driver updates can cause it too. From then on the chip refuses all
/// work of this process: NVIDIA says of CUDA that the process has to be started again. The words of a driver differ, so the chip itself is asked, with the smallest piece of work there is.
/// </summary>
public sealed class ChipWatch
{
    volatile string? _lost;

    public bool IsLost(string chip) => _lost == chip;

    /// <exception cref="ChipLostException">It is lost, and there is no use in trying.</exception>
    public void Check(string chip) { if (IsLost(chip)) throw new ChipLostException(chip); }

    /// <summary>After something has failed: whether it did because the chip is lost.</summary>
    /// <param name="ask">Waits for the chip to be done with all it has to do. It throws when the chip does not answer any more.</param>
    public bool HasLost(string chip, Action ask)
    {
        if (IsLost(chip)) return true;
        try { ask(); return false; }
        catch (ObjectDisposedException) { return false; } // it was given back, because another one was chosen
        catch (Exception) { _lost = chip; return true; }
    }
}
