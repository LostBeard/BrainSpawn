namespace BrainSpawn.Brain;

/// <summary>Errors of the engine that say nothing to the user, in plain words.</summary>
public static class EngineErrors
{
    /// <summary>Safari promises much more space than an iPhone has, so that a full one is only noticed while the file is written. What it says then helps nobody.</summary>
    public static string? Plainly(string? error) => NoRoom(error) ? "The model couldn't be saved. This device's storage may be full. Free up some space, then try again." : error;

    static bool NoRoom(string? error) => error?.Contains("could not store", StringComparison.OrdinalIgnoreCase) == true;
}
