using System.Text.Json;
using System.Text.Json.Serialization;
using BrainSpawn.Brain;
using BrainSpawn.Web.Services;
using SpawnDev.AI;

namespace BrainSpawn.Web.Chat;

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

}

public static class Telling
{
    /// <summary>The chat as the model gets it.</summary>
    /// <param name="first">What it is told before.</param>
    /// <param name="shows">The model is shown the pictures, by their ids. Otherwise it gets the text alone.</param>
    public static List<AiChatMessage> After(this IEnumerable<ChatMessage> messages, string first, bool shows = false)
    {
        var (gist, since) = messages.ToList().InShort();
        var told = since.SelectMany(m => m.Whole(shows)).ToList();
        if (gist is not null) first = $"{first.Trim()}\n\n{Gist.Told(gist)}";
        if (first.Trim() is { Length: > 0 } instructions) told.Insert(0, new("system", instructions));
        return told;
    }

    /// <summary>A message with the tools that were used for it, and with what it brought from files. That stands before the question: a small model answers what it has read last.</summary>
    public static IEnumerable<AiChatMessage> Whole(this ChatMessage m, bool shows = false) => (m.Steps ?? []).SelectMany(Tools.Told).Append(new AiChatMessage(m.Role, m.Read is { Count: > 0 } ? $"{m.FromFiles()}\n\n{m.Text}" : m.Text)
        { Pictures = shows && m.Pictures is { Count: > 0 } pictures ? [.. pictures.Select(p => AiChatPicture.FromId(p.Id))] : null });

    public static string FromFiles(this ChatMessage m) => string.Join("\n\n", (m.Read ?? []).Select(r => r.Text));

    /// <summary>What there is in the place of the beginning, and the messages after that.</summary>
    public static (string? Gist, List<ChatMessage> Since) InShort(this List<ChatMessage> messages) =>
        messages.FindLastIndex(m => m.Gist is not null) is >= 0 and var at ? (messages[at].Gist, messages[(at + 1)..]) : (null, messages);

    /// <summary>In tokens, roughly.</summary>
    /// <param name="pixels">What the model is shown of a picture at most.</param>
    public static int Size(this ChatMessage message, int pixels) => Whole(message).Sum(m => Gist.Tokens(m.Content)) + (message.Pictures ?? []).Sum(p => p.Tokens(pixels));
}
