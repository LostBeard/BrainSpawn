using SpawnDev.ILGPU.ML.Pipelines;

namespace BrainSpawn.Brain;

/// <summary>
/// A person's voice, which <see cref="ModelCatalogue.ForOwnVoices"/> can speak with. Nobody's voice is used without their knowing: it is recorded here while the person reads
/// <see cref="ToRead"/> aloud, which says that they agree, and it is kept only if those words were heard.
/// </summary>
/// <param name="Sound">One channel, each sample from -1 to 1.</param>
/// <param name="Rate">In samples per second.</param>
/// <param name="Words">What is said in it, word for word.</param>
public sealed record RecordedVoice(float[] Sound, int Rate, string Words)
{
    public const string ToRead = "This is my own voice, and I agree that this device may speak with it. The garden is quiet, and the birds sing before the sun is up.";

    /// <summary>In seconds. Reading it takes about nine.</summary>
    public const double Shortest = 5, Longest = 30;

    /// <summary>In letters, of the name of the person.</summary>
    public const int LongestName = 60;

    /// <summary>Of the words. The model that listens is a small one, and does not get every word right. The half that says that the person agrees cannot be missing.</summary>
    const double MostWrong = 0.3;

    /// <summary>Why a recording is not kept, in a sentence for the user. Null: it is all right.</summary>
    /// <param name="heard">What <see cref="ModelCatalogue.ForListening"/> has written down.</param>
    public static string? WrongWords(string heard) =>
        !heard.Any(char.IsLetterOrDigit) ? "No words were understood. Is the right microphone chosen?"
        : SpokenTextCheck.WordErrorRateStrict(ToRead, heard) > MostWrong ? $"The words were not understood well enough. This was heard: \"{(heard.Length > 200 ? heard[..200] + "..." : heard)}\" Read the whole text aloud, close to the microphone and where it is quiet." : null;
}
