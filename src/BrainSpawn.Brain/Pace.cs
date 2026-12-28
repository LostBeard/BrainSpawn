using System.Text.RegularExpressions;

namespace BrainSpawn.Brain;

/// <summary>How fast a model wrote its last answers on a chip.</summary>
/// <param name="Last">In tokens per second, the newest last.</param>
public sealed record Measured(string Chip, string Model, long Bytes, List<double> Last)
{
    /// <summary>The best one: what else the device did beside an answer made it slow for that one only.</summary>
    public double Speed => Last.Count == 0 ? 0 : Last.Max();
}

/// <summary>
/// How fast a model will write, before it is downloaded. For each token a chip reads all of a model, so the time goes by the size of its file, beside a part that is the same for all. Measured on
/// 2026-12-28, in tokens per second: a GeForce 940MX 22 with 386 MB, 18 with 639 MB and 10 with 1.1 GB; an RTX 2060 264 with 386 MB, 217 with 639 MB and 112 with 2.2 GB. It is about right for a
/// model that fits. One that does not fit is slower by far, and then nothing is said.
/// </summary>
public static partial class Pace
{
    const double WordsPerToken = 0.75;
    const long Toy = 100_000_000; // what a smaller one does says nothing about real ones
    const long GuessedBytes = 639_446_688; // of Qwen3 0.6B, for which the guess is made

    /// <summary>In tokens per second, from what others did on the same chip. Null: nobody knows.</summary>
    public static double? Of(ModelInfo model, IEnumerable<Measured> measured) => ReadsAll(model.Name + " " + model.File) ? Of(model.Bytes, measured) : null;

    public static double? Of(long bytes, IEnumerable<Measured> measured) =>
        bytes <= 0 ? null : measured.Where(m => m.Bytes >= Toy && m.Speed > 0).MinBy(m => Math.Abs(Math.Log((double)m.Bytes / bytes))) is { } near ? From(near.Bytes, near.Speed, bytes) : null;

    /// <summary>Before anything was measured, by the kind of chip (<see cref="DeviceWork.PowerOf"/>). Good for "fast" or "slow", and not for a number.</summary>
    public static double Guess(long bytes, double power) => From(GuessedBytes, 18 * Math.Pow(power / 0.5, 1.4), Math.Max(1, bytes)); // 18 tokens/s with 2 GB of memory, 213 with 12 GB

    const double Fixed = 0.0028; // seconds for each token, whatever the model: what is left on the RTX 2060 when the size is taken out. On a slow chip it does not show

    static double From(long knownBytes, double knownSpeed, long bytes)
    {
        var (part, time) = ((double)bytes / knownBytes, 1 / knownSpeed);
        var same = Math.Min(Fixed, time * 0.6);
        var other = same + (time - same) * part;
        return 1 / (part >= 1 ? other : Math.Max(other, time * (0.5 + part / 2))); // small models have about as many layers as larger ones, and gain less than their size says
    }

    /// <summary>So far from what was measured, the size is good for "fast" or "slow" only.</summary>
    public static bool IsFar(long bytes, IEnumerable<Measured> measured) => !measured.Any(m => m.Bytes >= Toy && m.Speed > 0 && bytes <= m.Bytes * 4 && m.Bytes <= bytes * 4);

    /// <summary>A mixture of experts reads only a part of itself for each token, and the size of the file does not say how much.</summary>
    public static bool ReadsAll(string name) => !Mixture().IsMatch(name);

    [GeneratedRegex(@"moe|mixtral|gpt-oss|(?<![a-z0-9])\d+x\d+(\.\d+)?b|(?<![a-z0-9])a\d+(\.\d+)?b(?![a-z0-9])", RegexOptions.IgnoreCase)]
    private static partial Regex Mixture();

    /// <summary>"about 13 words a second".</summary>
    public static string InWords(double tokens) => (tokens * WordsPerToken) switch
    {
        < 0.75 => "less than a word a second",
        < 1.5 => "about a word a second",
        < 20 and var words => $"about {words:0} words a second",
        var words => $"about {Math.Round(words / 10) * 10:0} words a second",
    };

    /// <summary>Beside someone who reads about four words a second.</summary>
    public static string BesideReading(double tokens) => (tokens * WordsPerToken) switch { >= 12 => "much faster than you read", >= 5 => "faster than you read", >= 3 => "about as fast as you read", _ => "slower than you read" };
}
