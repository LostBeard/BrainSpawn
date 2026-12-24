using SpawnDev.AI;

namespace BrainSpawn.Brain;

/// <summary>Something a model makes for the user. In the library it is kept with all that is needed to make it again.</summary>
/// <param name="Kind"><see cref="Speech"/> is the only one so far.</param>
/// <param name="Prompt">What the user has written.</param>
/// <param name="Model">The name of the model.</param>
/// <param name="At">When it was made, or asked for.</param>
/// <param name="Voice">The id of a <see cref="NaturalVoice"/>.</param>
/// <param name="FileName">Null as long as it is not made.</param>
/// <param name="Bytes">Of its file.</param>
/// <param name="Seconds">How long it plays.</param>
public sealed record Creation(string Id, string Kind, string Prompt, string Model, DateTimeOffset At, string? Voice = null, string? FileName = null, long Bytes = 0, double Seconds = 0)
{
    public const string Speech = "speech";

    /// <summary>In letters. It is about an hour of speech.</summary>
    public const int LongestPrompt = 50_000;

    public static Creation Say(string text, NaturalVoice voice) => new(Guid.NewGuid().ToString("N"), Speech, text.Trim(), ModelCatalogue.ForSpeaking.Name, DateTimeOffset.Now, voice.Id);

    /// <summary>What was read from a file or sent by a page. Null when it is nothing that can be made here.</summary>
    public static Creation? Checked(Creation? read) =>
        read is { Kind: Speech, Prompt.Length: <= LongestPrompt } && !string.IsNullOrWhiteSpace(read.Prompt) && Assistant.IsId(read.Id) && NaturalVoice.Find(read.Voice) is not null
        && (read.FileName is null || read.FileName == Path.GetFileName(read.FileName) && read.FileName.EndsWith(Ending, StringComparison.Ordinal)) ? read : null;

    const string Ending = ".wav";

    /// <summary>The name for its file: the first words, so that people find it, and a piece of the id, so that no two are the same.</summary>
    public string NameOfFile()
    {
        var words = string.Join(' ', string.Concat(Prompt.Take(60).Select(c => char.IsLetterOrDigit(c) ? c : c is '\'' or '-' ? c : ' ')).Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (Prompt.Length > 60 && words.LastIndexOf(' ') is > 20 and var end) words = words[..end]; // no half word
        return $"{(words.Length > 0 ? words : "Speech")} {Id[..6]}{Ending}";
    }
}

/// <summary>A thing that is being made, waits for that, or has failed.</summary>
public sealed record Making(Creation What, JobState State);

/// <param name="Made">The newest first.</param>
public sealed record WorkshopState(List<Making> Making, List<Creation> Made);
