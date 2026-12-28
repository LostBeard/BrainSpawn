namespace BrainSpawn.Brain;

/// <summary>
/// How long a model takes for a picture, a video or a 3D object. Before the first one on a device we can only say what was measured on a known one. It is not turned into a guess for other chips: too few
/// were measured for that.
/// </summary>
public static class MakingTime
{
    /// <summary>All measured on 2026-12-27 in the desktop app, with loading the model.</summary>
    const string Known = "a GeForce RTX 2060 with 12 GB of memory";

    /// <param name="made">What is in the library.</param>
    /// <param name="page">It would run in a browser, and that was not what was measured.</param>
    public static string? Of(ModelInfo model, IEnumerable<Creation>? made, bool page = false)
    {
        var own = (made ?? []).Where(c => c is { On: null, Took: > 0 } && c.Model == model.Name).OrderByDescending(c => c.At).ToList();
        // The quickest of the last few like the newest one: something else can have kept the chip busy beside one of them.
        if (own is [var last, ..] && What(last) is { } what) return $"Made {what} in {InWords(own.Where(c => Like(c) == Like(last)).Take(5).Min(c => c.Took))} on this device";
        return Measured(model) is { } then ? $"Made {then} on {Known}{(page ? ", in the desktop app" : "")}" : null;
    }

    static (int, int, double, int) Like(Creation c) => (c.Width, c.Height, c.Seconds, c.Sources().Count);

    static string? What(Creation c) => c.Kind switch
    {
        Creation.Picture => $"a {c.Width} x {c.Height} picture",
        Creation.Video => $"a {Math.Max(1, Math.Round(c.Seconds)):0}-second video",
        Creation.Object => "a 3D object",
        _ => null, // speech goes by the length of its text
    };

    static string? Measured(ModelInfo model) =>
        model == ModelCatalogue.Painters[0] ? "a 1024 x 1024 picture in about a minute" // 58.9 s
        : model == ModelCatalogue.Painters[1] ? "a 512 x 512 picture in about 20 seconds" // 18.9 s
        : model == ModelCatalogue.ForVideo ? "a 2-second video in less than 90 seconds" // 80 s at most, 704 x 480
        : model == ModelCatalogue.ForObjects ? "a 3D object in less than 3 minutes"
        : null;

    public static string InWords(double seconds) => seconds switch
    {
        < 8 => "a few seconds",
        < 52.5 => $"about {Math.Round(seconds / 5) * 5:0} seconds",
        < 90 => "about a minute",
        < 5400 => $"about {Math.Round(seconds / 60):0} minutes",
        _ => $"about {Math.Round(seconds / 3600):0} hours",
    };
}
