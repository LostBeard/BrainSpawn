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

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(ChatChoices))]
sealed partial class ChoicesJson : JsonSerializerContext;

/// <summary>The chat settings of this device. They hold for every chat, from the next question on.</summary>
public sealed class ChatSettings(LocalStore store)
{
    const string Key = "brainspawn.chat.settings";
    ChatChoices? _choices;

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
