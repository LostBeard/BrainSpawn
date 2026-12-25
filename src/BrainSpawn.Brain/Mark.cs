using System.Text.Json;
using System.Text.Json.Serialization;
using SpawnDev.AI;

namespace BrainSpawn.Brain;

/// <summary>An answer that an assistant is to learn: its user found it good, or wrote a better one. It is kept as it was in the chat, word for word, because that is what the model will meet again.</summary>
/// <param name="Id">Another one whenever something in it changes: what was learned from it before is out of date then.</param>
/// <param name="Chat">Where it was said.</param>
/// <param name="At">Its place among the messages there.</param>
/// <param name="Messages">What the assistant was told, what was said until then, and last of all the answer.</param>
public sealed record Mark(string Id, string Assistant, string Chat, int At, DateTimeOffset Time, List<AiChatMessage> Messages)
{
    /// <summary>The user wrote this answer. Otherwise the assistant did, and the user found it good.</summary>
    public bool Rewritten { get; init; }

    /// <summary>The places of earlier answers. They are there because of this one, and are not learned.</summary>
    public List<int>? OnlyShown { get; init; }

    /// <summary>The tools that it had, as the model was told of them.</summary>
    public List<string>? Tools { get; init; }

    /// <summary>It was asked to think first. The answer begins with what it thought then.</summary>
    public bool Think { get; init; }

    /// <summary>The model that was asked, by its name. One that has learned has a name of its own.</summary>
    public string? Model { get; init; }

    /// <summary>It is not learned, but shows whether the others have done any good. All of a chat are, or none: they are too much alike.</summary>
    public bool Aside { get; init; }

    /// <summary>With fewer, a model learns hardly more than their words.</summary>
    public const int LeastLearned = 8;

    /// <summary>With fewer, the test would be a matter of luck.</summary>
    public const int LeastAside = 2;

    [JsonIgnore] public string Question => Messages.FindLast(m => m.Role == "user" && !m.Content.StartsWith("<tool_response>", StringComparison.Ordinal))?.Content ?? "";

    [JsonIgnore] public string Answer => Think && Messages[^1].Content.IndexOf(EndOfThought, StringComparison.Ordinal) is >= 0 and var end ? Messages[^1].Content[(end + EndOfThought.Length)..].Trim() : Messages[^1].Content;

    const string EndOfThought = "</think>";

    /// <summary>An answer as the model wrote it.</summary>
    public static string Written(string? thought, string answer) => string.IsNullOrWhiteSpace(thought) ? answer : $"<think>\n{thought.Trim()}\n{EndOfThought}\n\n{answer}";

    public AiTrainingExample Example() => new(Messages) { OnlyShown = (OnlyShown ?? []).ToHashSet(), ToolsJson = Tools, Think = Think };

    /// <summary>What was read from a file or sent by a page. Null when nothing can be learned from it.</summary>
    public static Mark? Checked(Mark? read) => read is { Messages.Count: >= 2, At: >= 0 } && BrainSpawn.Brain.Assistant.IsId(read.Id) && BrainSpawn.Brain.Assistant.IsId(read.Assistant) && BrainSpawn.Brain.Assistant.IsId(read.Chat)
        && read.Messages.TrueForAll(m => m is { Role: "system" or "user" or "assistant", Content: not null }) && read.Messages.Exists(m => m.Role == "user") && read.Messages[^1] is { Role: "assistant" } last && last.Content.Trim().Length > 0
        && (read.OnlyShown ?? []).TrueForAll(i => i >= 0 && i < read.Messages.Count - 1) && (read.Tools ?? []).TrueForAll(IsJson) ? read : null;

    static bool IsJson(string? text)
    {
        if (text is null) return false;
        try { using var json = JsonDocument.Parse(text); return json.RootElement.ValueKind == JsonValueKind.Object; }
        catch (JsonException) { return false; }
    }
}
