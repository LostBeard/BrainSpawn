using BrainSpawn.Brain;
using SpawnDev.AI;
using SpawnDev.SpawnJS.JSObjects;

namespace BrainSpawn.Web.Brain;

/// <summary>What runs the models: a worker of this page, or the desktop app around it.</summary>
public interface IEngine
{
    /// <summary>The device and what is on its disk, without downloading or loading anything. <see cref="EngineState.Missing"/> says why it cannot run models at all.</summary>
    Task<EngineState> LookAsync();

    /// <summary>What is on the disk now, by model name. A model with nothing there may be absent.</summary>
    Task<Dictionary<string, ModelState>> OnDeviceAsync();

    /// <summary>Whether the model can come here: what is missing of it onto the disk, and all of it into memory. Null when nothing is known against it.</summary>
    Task<Shortage?> ShortageAsync(ModelInfo model);

    /// <summary>Asks the model and passes on its text as it is written. Downloads and loads it first if need be. Returns "stop", or "length" at the limit.</summary>
    /// <param name="tools">What the model may ask for, as <see cref="Tools.Definition"/> writes it. Null: nothing. The caller has it done, and asks again with what came of it.</param>
    /// <param name="onCall">Gets each tool the model asks for, after its text.</param>
    /// <param name="onThought">Gets what the model reasons before it answers. Null: it is not to.</param>
    /// <param name="goOn">The last message is an answer that broke off on another device: the model goes on with it.</param>
    /// <param name="keepAs">The chat's id: an engine that can keeps what it has read of a long one, while another chat is on the chip. Null: nothing may be kept of it.</param>
    /// <param name="whole">Rather than leave out the beginning of a chat that is too long, it fails with <see cref="ChatTooLongException"/>.</param>
    Task<string> AskAsync(ModelInfo model, IReadOnlyList<AiChatMessage> messages, AiGenerationOptions options, Action<string>? onThought, Action<string> onText, Action<AiChatUsage> onUsage, CancellationToken stop, IReadOnlyList<string>? tools = null, Action<AiToolCall>? onCall = null, bool goOn = false, bool whole = false, string? keepAs = null);

    /// <summary>The chat was deleted: what is kept of it for <see cref="AskAsync"/> goes, too.</summary>
    Task ForgetAsync(string chat) => Task.CompletedTask;

    /// <summary>Loads a chat model that is here, and lets it read what the first question will begin with, so that the first answer does not wait for that. A question that comes meanwhile goes first.</summary>
    /// <param name="system">Exactly as the question will have it, like <paramref name="tools"/> and <paramref name="think"/>.</param>
    Task WarmAsync(ModelInfo model, string? system, IReadOnlyList<string>? tools, bool think) => Task.CompletedTask;

    /// <summary>The browser has taken the graphics chip away and gives no new one: only a new page can go on.</summary>
    bool ChipGone => false;

    /// <summary>How often it has begun anew with nothing in memory: Safari's page in the background gives its worker up, and a browser ends one that needs too much. No model is loaded then, and no chat is known.</summary>
    int Restarts => 0;

    /// <summary>Lets a loaded model read a chat while the user still writes, pictures too, so that the question waits for its own words only. The question can come at any time and goes on behind it. Any other goes first and ends it.</summary>
    /// <param name="messages">Exactly as the question will have them, like the rest. A picture that is not asked about yet is in a last message without words.</param>
    /// <returns>Null: this engine does not do so.</returns>
    Task<AiReadAhead?> ReadAheadAsync(ModelInfo model, IReadOnlyList<AiChatMessage> messages, AiGenerationOptions options, IReadOnlyList<string>? tools, bool think, CancellationToken stop) => Task.FromResult<AiReadAhead?>(null);

    /// <summary>Writes down what is said, with <see cref="ModelCatalogue.ForListening"/>, which has to be here.</summary>
    /// <param name="sound">One channel, <see cref="Chat.Dictation.Rate"/> samples a second. It is handed over: nothing is left in it afterwards.</param>
    /// <param name="language">What is spoken, as Whisper's short code.</param>
    Task<string> HearAsync(Float32Array sound, string language);

    /// <summary>The same, and when each sentence was said, in seconds from the beginning of this sound.</summary>
    Task<List<SaidPart>> HearSentencesAsync(Float32Array sound, string language);

    /// <summary>Says a short text with <see cref="ModelCatalogue.ForSpeaking"/>, which has to be here. The sound, of <see cref="NaturalVoice.Rate"/> samples for a second, stays outside .NET.</summary>
    Task<Float32Array> SpeakAsync(string text, NaturalVoice voice);

    /// <summary>How much of a longer text <see cref="SpeakAsync"/> should get at a time, in letters.</summary>
    int SaidAtOnce => NaturalVoice.LongestPart;

    /// <summary>Turns texts into numbers that are close together when they mean something similar, with <see cref="ModelCatalogue.ForSearch"/>, which has to be here.</summary>
    Task<List<float[]>> MeaningsAsync(IReadOnlyList<string> texts, CancellationToken stop) => throw new NotSupportedException("This device can't compare what texts mean.");

    /// <summary>What it is busy with. Null when it does not say.</summary>
    Task<AiProgress?> ProgressAsync();

    /// <summary>Remembers a model that is not one of ours.</summary>
    Task AddAsync(ModelInfo model);

    /// <summary>Starts a download, or puts it behind the ones before it. <see cref="OnDeviceAsync"/> tells how far it is.</summary>
    Task DownloadAsync(ModelInfo model);

    /// <summary>Which models here have another version where they came from. It asks those places, so only when somebody looks at the models.</summary>
    Task<IReadOnlyList<ModelUpdate>> UpdatesAsync(CancellationToken stop) => Task.FromResult<IReadOnlyList<ModelUpdate>>([]);

    /// <summary>Reads the files of a model once, to know which version they are. Null: it is not here.</summary>
    Task<ModelUpdate?> CheckStoredAsync(ModelInfo model, CancellationToken stop) => Task.FromResult<ModelUpdate?>(null);

    /// <summary>What is here stays, and the next start goes on from there.</summary>
    Task StopDownloadAsync(ModelInfo model);

    /// <summary>Removes the file, and forgets a model that was added.</summary>
    Task DeleteAsync(ModelInfo model);

    /// <summary>Whether a model that nobody chose a length for is loaded again with a longer one when its chat needs that.</summary>
    bool Grows => false;

    /// <summary>Whether single models can have settings of their own here.</summary>
    bool TakesChoices => false;

    /// <summary>Whether the settings have a length of chat for all models, which counts where nothing is chosen for a single one.</summary>
    bool HasLengthForAll => false;

    /// <summary>What the user has chosen for this model. It counts from its next answer.</summary>
    Task ChooseAsync(ModelInfo model, ModelChoice choice) => throw new NotSupportedException();
}

public enum Shortage { Disk }

/// <param name="Device">The chip, by name, when it is known.</param>
/// <param name="Large">It can take a model of about 2 GB.</param>
/// <param name="Memory">What a model may take, in bytes. 0 when nobody knows, as in a browser.</param>
/// <param name="Unknown">Nobody can know how much memory there is, as in a browser.</param>
/// <param name="Most">Where nobody knows: what the system gives a page at most, as on an iPhone. 0: no such limit is known.</param>
/// <param name="Crawls">Something is missing, but chat models run all the same, and very slowly.</param>
public sealed record EngineState(string? Missing, bool Large, string? Device = null, long Memory = 0, bool Unknown = false, long Ram = 0, long Free = 0, bool Drafts = false, long Most = 0, bool Crawls = false);
