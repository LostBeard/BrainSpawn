using SpawnDev.AI;
using SpawnDev.AI.Server;

namespace BrainSpawn.Brain;

/// <summary>Something a model makes for the user. In the library it is kept with all that is needed to make it again.</summary>
/// <param name="Kind"><see cref="Speech"/>, <see cref="Picture"/>, <see cref="Video"/>, <see cref="Object"/>, or what nothing here has made: <see cref="Given"/>, a picture, and <see cref="Recording"/>, a person's voice.</param>
/// <param name="Prompt">What the user has written. Of a recording: what is said in it, word for word. Of an object: the words of its picture.</param>
/// <param name="Model">The name of the model.</param>
/// <param name="At">When it was made, or asked for.</param>
/// <param name="Voice">Of speech: the id of a <see cref="NaturalVoice"/>. Of a recording, and of speech with the voice that was recorded: the name of the person.</param>
/// <param name="FileName">Null as long as it is not made.</param>
/// <param name="Bytes">Of its file.</param>
/// <param name="Seconds">How long it plays. Of a video this is known from the beginning.</param>
/// <param name="Width">Of a picture or a video, like <paramref name="Height"/>.</param>
/// <param name="Seed">The same one draws the same picture or video again. Null: any, and once it is made, this says which it was.</param>
/// <param name="From">The pictures it is made from: their ids, with a space between. A video begins with the first one, and ends with the second. Of speech: the recordings with whose voices it is said, or null.</param>
/// <param name="On">The device of the hive that makes it, by its id. Null: this one. It is kept here all the same.</param>
/// <param name="Words">Of speech with the voice of a recording: what is said in that, word for word. The model needs both.</param>
/// <param name="Took">How long it was made, in seconds, with loading the model. 0: not known.</param>
/// <param name="Cast">Of speech with several voices (<see cref="Script"/>): whose lines each of them says. <paramref name="Voice"/> says everything else. With several voices each is the id of a <see cref="NaturalVoice"/> or of a recording.</param>
public sealed record Creation(string Id, string Kind, string Prompt, string Model, DateTimeOffset At, string? Voice = null, string? FileName = null, long Bytes = 0, double Seconds = 0, int Width = 0, int Height = 0, int? Seed = null, string? From = null, string? On = null, string? Words = null, double Took = 0, IReadOnlyList<Role>? Cast = null)
{
    public const string Speech = "speech", Picture = "picture", Video = "video", Object = "object", Given = "given", Recording = "recording";

    /// <summary>Of the pictures that one can be made from. The models take more, but each costs time and memory.</summary>
    public const int MostSources = 4;

    /// <summary>Of the pictures that a video can be made from: its beginning and its end.</summary>
    public const int MostEnds = 2;

    /// <summary>Of one of them, in bytes, when another device is to make something from it. The page makes them smaller than that.</summary>
    public const int LargestSource = 16 << 20;

    /// <summary>In letters. It is about an hour of speech.</summary>
    public const int LongestPrompt = 50_000;

    /// <summary>In letters. The models that draw read no more than this.</summary>
    public const int LongestDescription = 2_000;

    public static Creation Say(string text, NaturalVoice voice) => new(Guid.NewGuid().ToString("N"), Speech, text.Trim(), ModelCatalogue.ForSpeaking.Name, DateTimeOffset.Now, voice.Id);

    /// <summary>A conversation or a story: each of them has a voice, and the narrator, too.</summary>
    /// <exception cref="ArgumentException">There are only names in it.</exception>
    public static Creation Say(string text, NaturalVoice narrator, IReadOnlyList<Role> cast) => Say(text, narrator) with { Cast = cast } is var all && all.Lines().Count > 0 ? all : throw new ArgumentException("There's nothing to say yet.");

    /// <summary>The same, and some of them speak with voices that were recorded.</summary>
    /// <param name="narrator">The id of a <see cref="NaturalVoice"/> or of a recording, like the voices of the cast.</param>
    /// <param name="recordings">Those that there are.</param>
    /// <exception cref="ArgumentException">There are only names in it, or the recordings cannot be used together.</exception>
    public static Creation Say(string text, string narrator, IReadOnlyList<Role> cast, IReadOnlyList<Creation> recordings)
    {
        var heard = Script.Lines(text.Trim(), cast, narrator).Select(l => l.Voice).ToHashSet();
        string Used(string voice) => heard.Contains(voice) ? voice : NaturalVoice.Default.Id; // the recording of somebody who says nothing is not needed
        var all = Say(text, NaturalVoice.Default, [.. cast.Select(r => r with { Voice = Used(r.Voice) })]) with { Voice = Used(narrator) };
        List<Creation> own = [.. recordings.Where(r => heard.Contains(r.Id))];
        if (own.Count == 0) return all;
        if (own.Exists(r => r.Prompt != own[0].Prompt)) throw new ArgumentException("These voices were recorded with different versions of BrainSpawn. Record the older ones again to use them together.");
        return all with { Model = ModelCatalogue.ForOwnVoices.Name, From = string.Join(' ', own.Select(r => r.Id)), Words = own[0].Prompt };
    }

    /// <summary>The names of the models that are needed for it. Natural voices and recorded ones have different models.</summary>
    public IReadOnlyList<string> Models() => Cast is null ? [Model] : [.. Lines().Select(l => Sources().Contains(l.Voice) ? ModelCatalogue.ForOwnVoices.Name : ModelCatalogue.ForSpeaking.Name).Distinct()];

    /// <summary>What is to be said, and with which voice, one after the other.</summary>
    public IReadOnlyList<SpokenLine> Lines() => Cast is { Count: > 0 } cast ? Script.Lines(Prompt, cast, Voice!) : [new(Prompt, Voice!)];

    /// <summary>Speech with the voice of a recording.</summary>
    public static Creation SayAs(string text, Creation recording)
        => new(Guid.NewGuid().ToString("N"), Speech, text.Trim(), ModelCatalogue.ForOwnVoices.Name, DateTimeOffset.Now, recording.Voice, From: recording.Id, Words: recording.Prompt);

    /// <summary>A person's voice, recorded while they read <see cref="RecordedVoice.ToRead"/>.</summary>
    /// <param name="name">Of the person.</param>
    /// <exception cref="ArgumentException">It is too short or too long.</exception>
    public static Creation Record(string? name, double seconds)
    {
        if (seconds < RecordedVoice.Shortest) throw new ArgumentException("The recording is too short. Please read the whole text aloud.");
        if (seconds > RecordedVoice.Longest) throw new ArgumentException($"The recording is too long. It can be up to {RecordedVoice.Longest:0} seconds.");
        name = name?.Trim() is { Length: > 0 } said ? said[..Math.Min(said.Length, RecordedVoice.LongestName)] : "My voice";
        return new(Guid.NewGuid().ToString("N"), Recording, RecordedVoice.ToRead, "", DateTimeOffset.Now, name, Seconds: seconds);
    }

    /// <summary>Speech with the voice of a recording, not with a <see cref="NaturalVoice"/>. Of several voices, at least one.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public bool IsInOwnVoice => Kind == Speech && Model == ModelCatalogue.ForOwnVoices.Name;

    /// <summary>The user has brought it. No model makes such a thing.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public bool IsBrought => Kind is Given or Recording;

    /// <summary>Whether this can be made from that.</summary>
    public bool Suits(Creation source) => Kind == Speech ? source.Kind == Recording && source.Prompt == Words : source.Kind is Picture or Given;

    /// <summary>For the user, when one of <see cref="Sources"/> cannot be found.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public string SourceIsGone => Kind == Speech ? Cast is not null ? "A recording of one of these voices is no longer in the library." : "The recording of this voice is no longer in the library." : "A picture needed for this is no longer in the library.";

    /// <param name="painter">One of <see cref="ModelCatalogue.Painters"/>, by name.</param>
    public static Creation Draw(string description, string painter, int width, int height, int? seed = null)
        => new(Guid.NewGuid().ToString("N"), Picture, description.Trim(), painter, DateTimeOffset.Now, Width: width, Height: height, Seed: seed);

    /// <summary>A video, of <see cref="ModelCatalogue.ForVideo"/>.</summary>
    /// <param name="seconds">It becomes the length closest to this that the model can make.</param>
    public static Creation Film(string description, int width, int height, double seconds, int? seed = null)
        => new(Guid.NewGuid().ToString("N"), Video, description.Trim(), ModelCatalogue.ForVideo.Name, DateTimeOffset.Now, Seconds: LengthOf(ModelCatalogue.Filming.FramesFor(seconds)), Width: width, Height: height, Seed: seed);

    /// <summary>A 3D object of what is in a picture, of <see cref="ModelCatalogue.ForObjects"/>.</summary>
    public static Creation Shape(Creation picture, int? seed = null)
        => new(Guid.NewGuid().ToString("N"), Object, picture.Prompt[..Math.Min(picture.Prompt.Length, LongestDescription)], ModelCatalogue.ForObjects.Name, DateTimeOffset.Now, Seed: seed, From: picture.Id);

    static double LengthOf(int frames) => (double)frames / ModelCatalogue.Filming.FrameRate;

    /// <summary>A picture that the user has brought.</summary>
    /// <param name="name">Of its file.</param>
    public static Creation Bring(string? name, int width, int height)
    {
        var words = Path.GetFileNameWithoutExtension(name)?.Trim();
        return new(Guid.NewGuid().ToString("N"), Given, words is { Length: > 0 } ? words[..Math.Min(words.Length, LongestDescription)] : "Your picture", "", DateTimeOffset.Now, Width: width, Height: height);
    }

    /// <summary>A size like that of another picture, as the models can draw it: multiples of 16, from 256 to 1024.</summary>
    public static (int Width, int Height) SizeLike(int width, int height)
    {
        var scale = Math.Clamp(1, 256.0 / Math.Min(width, height), Math.Max(256.0 / Math.Min(width, height), 1024.0 / Math.Max(width, height)));
        if (Math.Max(width, height) * scale > 1024) scale = 1024.0 / Math.Max(width, height);
        return (Fit(width), Fit(height));

        int Fit(int side) => Math.Clamp((int)Math.Round(side * scale / 16) * 16, 256, 1024);
    }

    /// <summary>What was read from a file or sent by a page. Null when it is nothing that can be made here.</summary>
    public static Creation? Checked(Creation? read) =>
        read is { Prompt: not null, Id: not null } && !string.IsNullOrWhiteSpace(read.Prompt) && Assistant.IsId(read.Id) && read.Kind switch
        {
            Speech => read.Prompt.Length <= LongestPrompt && (!read.IsInOwnVoice ? NaturalVoice.Find(read.Voice) is not null
                : read.Cast is not null ? read.Words is { Length: > 0 and <= LongestDescription } && read.Sources() is { Count: > 0 and <= Script.MostRoles + 1 } voices && voices.All(Assistant.IsId) && (voices.Contains(read.Voice) || NaturalVoice.Find(read.Voice) is not null)
                : IsName(read.Voice) && read.Words is { Length: > 0 and <= LongestDescription } && read.Sources() is [var recording] && Assistant.IsId(recording)),
            Recording => read is { FileName: not null, Seconds: > 0 } && IsName(read.Voice) && read.Prompt.Length <= LongestDescription,
            Picture => read.Prompt.Length <= LongestDescription && ModelCatalogue.Painting(read.Model) is { } painter && painter.WrongSize(read.Width, read.Height) is null
                && read.Sources() is var sources && sources.Count <= Math.Min(MostSources, painter.MaxReferences) && sources.All(Assistant.IsId),
            Video => read.Prompt.Length <= LongestDescription && read.Model == ModelCatalogue.ForVideo.Name && ModelCatalogue.Filming.WrongSize(read.Width, read.Height) is null
                && read.Seconds == LengthOf(ModelCatalogue.Filming.FramesFor(read.Seconds)) && read.Sources() is var ends && ends.Count <= MostEnds && ends.All(Assistant.IsId),
            Object => read.Prompt.Length <= LongestDescription && read.Model == ModelCatalogue.ForObjects.Name && read.Sources() is [var picture] && Assistant.IsId(picture),
            Given => read is { FileName: not null, Width: > 0, Height: > 0 },
            _ => false,
        }
        && (read.Cast is null || read.Kind == Speech && Script.IsCast(read.Cast, read.IsInOwnVoice ? read.Sources() : []))
        && read.On is null or { Length: >= 8 and <= 128 } && (read.On?.All(char.IsAsciiHexDigit) ?? true)
        && (read.FileName is null || read.FileName == Path.GetFileName(read.FileName) && read.FileName.EndsWith(read.Ending, StringComparison.Ordinal)) ? read : null;

    /// <summary>As it goes into a backup, or comes out of one: finished, with its file, and without the device of the hive that made it. Null when it is not finished or not in order.</summary>
    public static Creation? ForBackup(Creation? read) => Checked(read) is { FileName: not null, Bytes: > 0 } good ? good with { On = null } : null;

    /// <summary>The name of its file in a backup. It says nothing about what is in it.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public string PackedName => Id + Ending;

    static bool IsName(string? name) => name is { Length: <= RecordedVoice.LongestName } && !string.IsNullOrWhiteSpace(name);

    /// <summary>What can be made, without what is only known when it is made. It may have been made before.</summary>
    /// <exception cref="ArgumentException">It cannot be made.</exception>
    public static Creation Wish(Creation asked) => Checked(asked) is { IsBrought: false } good ? good with { FileName = null, Bytes = 0, Took = 0, Seconds = good.Kind == Video ? good.Seconds : 0 }
        : throw new ArgumentException("This can't be created here.");

    string Ending => Kind switch { Speech or Recording => ".wav", Video => VideoFile.Ending, Object => ".glb", _ => ".png" };

    /// <summary>More than its file can have, in bytes: a picture or a video that could not be made smaller, or a second of sound for each letter.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public long LargestFile => (1 << 20) + Kind switch
    {
        Picture => 5L * Width * Height,
        Video => 3L * Width * Height * Frames / 2, // a byte for the light of each pixel, and two of colour for four of them
        Object => 64L << 20, // 150,000 triangles take about 16 MB, and its two textures 32 MB if they could not be made smaller
        _ => 4L * NaturalVoice.Rate * Prompt.Length,
    };

    int Frames => ModelCatalogue.Filming.FramesFor(Seconds);

    /// <summary>The ids of the pictures it is made from, or of the recordings.</summary>
    public IReadOnlyList<string> Sources() => From?.Split(' ', StringSplitOptions.RemoveEmptyEntries) ?? [];

    /// <summary>What a browser has to know about its file.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public string MediaType => Kind switch { Speech or Recording => "audio/wav", Video => VideoFile.MediaType, Object => "model/gltf-binary", _ => "image/png" };

    /// <summary>How much there is to do, as <see cref="JobState.Total"/> counts it.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public long Work => Kind switch { Picture => (ModelCatalogue.Painting(Model)?.Steps ?? 1) + 1, Video => FilmSteps + 2, Object => ShapeSteps, _ => Prompt.Length };

    const int FilmSteps = 7, ShapeSteps = 6;

    /// <summary>Says that a chat has the chip, and when that is over.</summary>
    public Action<bool> Waits(JobReport report) => waits => report(0, Work, waits ? "Waiting for an answer in a chat" : null);

    /// <summary>The picture as the engine wants to be asked for it.</summary>
    /// <param name="sources">Those of <see cref="Sources"/>.</param>
    public AiImageRequest ToDraw(JobReport report, IReadOnlyList<AiImageInput> sources) => new(Prompt)
    {
        Model = Model, Width = Width, Height = Height, Seed = Seed, References = sources,
        // The pixels at the end count like one more step.
        Progress = p => report(p.Stage switch { AiImageStage.Drawing => p.Step - 1, AiImageStage.Finishing => p.Steps, _ => 0 }, p.Steps + 1, p.Stage switch
        {
            AiImageStage.Reading => sources.Count > 0 ? "Looking at your picture" : "Reading your description", AiImageStage.Loading => "Loading the model", AiImageStage.Finishing => "Finishing",
            _ => p.Steps == 1 ? "Drawing" : $"Drawing, step {p.Step} of {p.Steps}",
        }),
    };

    /// <summary>The video as the engine wants to be asked for it.</summary>
    /// <param name="ends">Those of <see cref="Sources"/>.</param>
    public AiVideoRequest ToFilm(JobReport report, IReadOnlyList<AiImageInput> ends) => new(Prompt)
    {
        Model = Model, Width = Width, Height = Height, Frames = Frames, Seed = Seed, First = ends.ElementAtOrDefault(0), Last = ends.ElementAtOrDefault(1),
        // The pixels and the file count like one more step each.
        Progress = p => report(p.Stage switch { AiVideoStage.Drawing => p.Step - 1, AiVideoStage.Finishing => p.Steps, AiVideoStage.Writing => p.Steps + 1, _ => 0 }, p.Steps + 2, p.Stage switch
        {
            AiVideoStage.Reading => ends.Count > 0 ? "Reading your description and looking at your pictures" : "Reading your description", AiVideoStage.Loading => "Loading the model",
            AiVideoStage.Finishing => "Finishing", AiVideoStage.Writing => "Making the file", _ => $"Drawing, step {p.Step} of {p.Steps}",
        }),
    };

    /// <summary>The 3D object as the engine wants to be asked for it.</summary>
    /// <param name="picture">That of <see cref="Sources"/>.</param>
    public AiMeshRequest ToShape(JobReport report, AiImageInput picture) => new(picture)
    {
        Model = Model, Seed = Seed,
        Progress = stage => report((int)stage, ShapeSteps, stage switch
        {
            AiMeshStage.CuttingOut => "Finding the object in the picture", AiMeshStage.Looking => "Looking at it", AiMeshStage.Roughing => "Creating the rough shape", AiMeshStage.Shaping => "Making the surface",
            AiMeshStage.Colouring => "Coloring it", _ => "Making the file",
        }),
    };

    /// <summary>The name for its file: the first words, so that people find it, and a piece of the id, so that no two are the same.</summary>
    public string NameOfFile()
    {
        var text = Kind == Recording ? $"Voice of {Voice}" : Prompt;
        var words = string.Join(' ', string.Concat(text.Take(60).Select(c => char.IsLetterOrDigit(c) ? c : c is '\'' or '-' ? c : ' ')).Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (text.Length > 60 && words.LastIndexOf(' ') is > 20 and var end) words = words[..end]; // no half word
        return $"{(words.Length > 0 ? words : Kind switch { Speech or Recording => "Speech", Video => "Video", Object => "Object", _ => "Picture" })} {Id[..6]}{Ending}";
    }
}

/// <summary>A thing that is being made, waits for that, or has failed.</summary>
public sealed record Making(Creation What, JobState State);

/// <param name="Made">The newest first.</param>
public sealed record WorkshopState(List<Making> Making, List<Creation> Made);
