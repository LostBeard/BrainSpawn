using SpawnDev.AI.Server;

namespace BrainSpawn.Brain;

/// <summary>A voice of <see cref="ModelCatalogue.ForSpeaking"/>. It sounds the same on every device.</summary>
/// <param name="Id">"kokoro:af_heart". The first letter says where the speaker is from, the second one is f or m.</param>
/// <param name="Name">"Heart".</param>
/// <param name="Language">"en-US" or "en-GB".</param>
public sealed record NaturalVoice(string Id, string Name, string Language)
{
    /// <summary>In samples per second.</summary>
    public const int Rate = 24_000;

    /// <summary>In letters: more than this is said in several parts.</summary>
    public const int LongestPart = 250;

    /// <summary>In letters: about a sentence. The desktop app says one after the other, so that the first is heard soon, and it takes no longer than all in one go.</summary>
    public const int ShortPart = 90;

    /// <summary>The ones the model speaks best with come first.</summary>
    public static readonly IReadOnlyList<NaturalVoice> All = [.. AiVoiceEngine.KokoroVoiceIds
        .Select(id => new NaturalVoice(id, char.ToUpperInvariant(id[AiVoiceEngine.KokoroPrefix.Length + 3]) + id[(AiVoiceEngine.KokoroPrefix.Length + 4)..], id[AiVoiceEngine.KokoroPrefix.Length] == 'b' ? "en-GB" : "en-US"))
        .OrderByDescending(v => v.Id == AiVoiceEngine.DefaultKokoroVoiceId)];

    public static NaturalVoice Default => All[0];

    /// <summary>By its id, or as other programs may call it: "af_heart", "heart", and OpenAI's "alloy", "echo", "fable", "onyx" and "nova", which this model has, too.</summary>
    public static NaturalVoice? Find(string? name) => All.FirstOrDefault(v => v.Id == name || v.Id[AiVoiceEngine.KokoroPrefix.Length..] == name || v.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>A text in parts of whole sentences, as many as fit into <paramref name="most"/> letters. A longer sentence is a part of its own, and one above <see cref="LongestPart"/> ends at a comma.</summary>
    public static List<string> Parts(string text, int most = LongestPart) => AiVoiceEngine.SplitIntoSpeakableChunks(text, most, clauseSplitOver: LongestPart);
}
