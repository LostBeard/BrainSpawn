using SpawnDev.AI;
using SpawnDev.AI.Server;

namespace BrainSpawn.Brain;

/// <summary>Something a model makes for the user. In the library it is kept with all that is needed to make it again.</summary>
/// <param name="Kind"><see cref="Speech"/> or <see cref="Picture"/>.</param>
/// <param name="Prompt">What the user has written.</param>
/// <param name="Model">The name of the model.</param>
/// <param name="At">When it was made, or asked for.</param>
/// <param name="Voice">Of speech: the id of a <see cref="NaturalVoice"/>.</param>
/// <param name="FileName">Null as long as it is not made.</param>
/// <param name="Bytes">Of its file.</param>
/// <param name="Seconds">How long it plays.</param>
/// <param name="Width">Of a picture, like <paramref name="Height"/>.</param>
/// <param name="Seed">The same one draws the same picture again. Null: any, and once it is made, this says which it was.</param>
public sealed record Creation(string Id, string Kind, string Prompt, string Model, DateTimeOffset At, string? Voice = null, string? FileName = null, long Bytes = 0, double Seconds = 0, int Width = 0, int Height = 0, int? Seed = null)
{
    public const string Speech = "speech", Picture = "picture";

    /// <summary>In letters. It is about an hour of speech.</summary>
    public const int LongestPrompt = 50_000;

    /// <summary>In letters. The models that draw read no more than this.</summary>
    public const int LongestDescription = 2_000;

    public static Creation Say(string text, NaturalVoice voice) => new(Guid.NewGuid().ToString("N"), Speech, text.Trim(), ModelCatalogue.ForSpeaking.Name, DateTimeOffset.Now, voice.Id);

    /// <param name="painter">One of <see cref="ModelCatalogue.Painters"/>, by name.</param>
    public static Creation Draw(string description, string painter, int width, int height, int? seed = null)
        => new(Guid.NewGuid().ToString("N"), Picture, description.Trim(), painter, DateTimeOffset.Now, Width: width, Height: height, Seed: seed);

    /// <summary>What was read from a file or sent by a page. Null when it is nothing that can be made here.</summary>
    public static Creation? Checked(Creation? read) =>
        read is { Prompt: not null, Id: not null } && !string.IsNullOrWhiteSpace(read.Prompt) && Assistant.IsId(read.Id) && read.Kind switch
        {
            Speech => read.Prompt.Length <= LongestPrompt && NaturalVoice.Find(read.Voice) is not null,
            Picture => read.Prompt.Length <= LongestDescription && ModelCatalogue.Painting(read.Model) is { } painter && painter.WrongSize(read.Width, read.Height) is null,
            _ => false,
        }
        && (read.FileName is null || read.FileName == Path.GetFileName(read.FileName) && read.FileName.EndsWith(read.Ending, StringComparison.Ordinal)) ? read : null;

    string Ending => Kind == Picture ? ".png" : ".wav";

    /// <summary>What a browser has to know about its file.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public string MediaType => Kind == Picture ? "image/png" : "audio/wav";

    /// <summary>How much there is to do, as <see cref="JobState.Total"/> counts it.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public long Work => Kind == Picture ? (ModelCatalogue.Painting(Model)?.Steps ?? 1) + 1 : Prompt.Length;

    /// <summary>The picture as the engine wants to be asked for it.</summary>
    public AiImageRequest ToDraw(JobReport report) => new(Prompt)
    {
        Model = Model, Width = Width, Height = Height, Seed = Seed,
        // The pixels at the end count like one more step.
        Progress = p => report(p.Stage switch { AiImageStage.Drawing => p.Step - 1, AiImageStage.Finishing => p.Steps, _ => 0 }, p.Steps + 1, p.Stage switch
        {
            AiImageStage.Reading => "Reading your words", AiImageStage.Loading => "Getting the model ready", AiImageStage.Finishing => "Finishing",
            _ => p.Steps == 1 ? "Drawing" : $"Drawing, step {p.Step} of {p.Steps}",
        }),
    };

    /// <summary>The name for its file: the first words, so that people find it, and a piece of the id, so that no two are the same.</summary>
    public string NameOfFile()
    {
        var words = string.Join(' ', string.Concat(Prompt.Take(60).Select(c => char.IsLetterOrDigit(c) ? c : c is '\'' or '-' ? c : ' ')).Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (Prompt.Length > 60 && words.LastIndexOf(' ') is > 20 and var end) words = words[..end]; // no half word
        return $"{(words.Length > 0 ? words : Kind == Picture ? "Picture" : "Speech")} {Id[..6]}{Ending}";
    }
}

/// <summary>A thing that is being made, waits for that, or has failed.</summary>
public sealed record Making(Creation What, JobState State);

/// <param name="Made">The newest first.</param>
public sealed record WorkshopState(List<Making> Making, List<Creation> Made);
