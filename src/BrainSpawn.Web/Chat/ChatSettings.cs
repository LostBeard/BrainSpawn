using System.Text.Json;
using System.Text.Json.Serialization;
using BrainSpawn.Brain;
using BrainSpawn.Web.Services;
using SpawnDev.AI;

namespace BrainSpawn.Web.Chat;

/// <summary>How models should answer. The defaults suit the small models on offer.</summary>
/// <param name="Instructions">Told to the model before every chat. Empty: nothing is.</param>
/// <param name="Temperature">How freely it picks its words. At 0 it always takes the likeliest, so the same question gets the same answer.</param>
/// <param name="TopP">It picks among the likeliest words that together have this share.</param>
/// <param name="Repetition">Above 1, words it has just used become less likely.</param>
/// <param name="LongestAnswer">In tokens. 0: what suits the model.</param>
/// <param name="Think">Models that can are to reason before they answer.</param>
public sealed record ChatChoices(string Instructions = "", double Temperature = 0.7, double TopP = 0.9, double Repetition = 1.05, int LongestAnswer = 0, bool Think = false)
{
    public const int LongestInstructions = 4000;

    /// <summary>What another version or a curious user may have stored, brought back to what the engine takes.</summary>
    public ChatChoices Checked() => new(
        Instructions is { Length: > LongestInstructions } ? Instructions[..LongestInstructions] : Instructions ?? "",
        Within(Temperature, 0, 2, 0.7), Within(TopP, 0.05, 1, 0.9), Within(Repetition, 1, 2, 1.05), Math.Clamp(LongestAnswer, 0, 32768), Think);

    static double Within(double value, double least, double most, double otherwise) => double.IsFinite(value) ? Math.Clamp(value, least, most) : otherwise;
}

/// <summary>Chat settings kept under a name.</summary>
public sealed record ChatPreset(string Name, ChatChoices Choices)
{
    public const int LongestName = 40;
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(ChatChoices))]
[JsonSerializable(typeof(List<ChatPreset>))]
sealed partial class ChoicesJson : JsonSerializerContext;

/// <summary>The chat settings of this device. They hold for every chat, from the next question on.</summary>
public sealed class ChatSettings(LocalStore store)
{
    const string Key = "brainspawn.chat.settings", PresetsKey = "brainspawn.chat.presets";
    ChatChoices? _choices;
    List<ChatPreset>? _presets;

    public ChatChoices Choices
    {
        get => _choices ??= Read();
        set
        {
            _choices = value.Checked();
            store.Set(Key, _choices == new ChatChoices() ? null : JsonSerializer.Serialize(_choices, ChoicesJson.Default.ChatChoices));
        }
    }

    ChatChoices Read()
    {
        try { return store.Get(Key) is { Length: > 0 } saved && JsonSerializer.Deserialize(saved, ChoicesJson.Default.ChatChoices) is { } choices ? choices.Checked() : new(); }
        catch (JsonException) { return new(); }
    }

    /// <summary>In the order of their names.</summary>
    public IReadOnlyList<ChatPreset> Presets => _presets ??= ReadPresets();

    /// <summary>Keeps the present settings under this name, instead of those that had it. False when the browser did not store them.</summary>
    public bool Keep(string name)
    {
        name = name.Trim();
        return Write([.. Others(name), new(name.Length > ChatPreset.LongestName ? name[..ChatPreset.LongestName] : name, Choices)]);
    }

    public void Forget(string name) => Write([.. Others(name)]);

    // From the store, not from memory: another tab may have added some.
    IEnumerable<ChatPreset> Others(string name) => ReadPresets().Where(p => !string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));

    bool Write(List<ChatPreset> presets)
    {
        _presets = InOrder(presets);
        return store.Set(PresetsKey, presets.Count == 0 ? null : JsonSerializer.Serialize(_presets, ChoicesJson.Default.ListChatPreset));
    }

    List<ChatPreset> ReadPresets()
    {
        try
        {
            return store.Get(PresetsKey) is { Length: > 0 } saved && JsonSerializer.Deserialize(saved, ChoicesJson.Default.ListChatPreset) is { } presets
                ? InOrder(presets.Where(p => p is { Name.Length: > 0, Choices: not null }).Select(p => p with { Choices = p.Choices.Checked() })) : [];
        }
        catch (JsonException) { return []; }
    }

    static List<ChatPreset> InOrder(IEnumerable<ChatPreset> presets) => [.. presets.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)];

    /// <summary>Whether this model is to reason before it answers.</summary>
    public bool Think(ModelInfo model) => Choices.Think && model.Thinks;

    public AiGenerationOptions For(ModelInfo model) => new()
    {
        MaxOutputTokens = (Choices.LongestAnswer > 0 ? Choices.LongestAnswer : model.LongestAnswer) + (Think(model) ? ModelCatalogue.LongestThought : 0),
        Strategy = Choices.Temperature > 0 ? "top_p" : "greedy",
        Temperature = (float)Choices.Temperature,
        TopP = (float)Choices.TopP,
        RepetitionPenalty = (float)Choices.Repetition,
    };

    /// <summary>The chat as the model gets it.</summary>
    public List<AiChatMessage> Told(IEnumerable<ChatMessage> messages)
    {
        var told = messages.Select(m => new AiChatMessage(m.Role, m.Text)).ToList();
        if (Choices.Instructions.Trim() is { Length: > 0 } instructions) told.Insert(0, new("system", instructions));
        return told;
    }
}
