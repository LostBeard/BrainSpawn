using System.Text.Json;

namespace BrainSpawn.Brain;

/// <summary>A question of a model to the user, with answers to choose from. The user can always write another one.</summary>
public sealed record ChoiceQuestion(string Question, IReadOnlyList<string> Choices);

/// <summary>The tool with which an assistant asks back, instead of guessing what is meant. It works only where somebody sits in front of the chat.</summary>
public static class AskUser
{
    public const string Name = "ask_user";
    const int MostChoices = 6, LongestQuestion = 500, LongestChoice = 120, LongestAnswer = 2000;

    public static readonly ToolInfo Info = new(Name, "Ask you a question", "Asks the user one question, with answers to choose from.",
        """{"type":"object","properties":{"question":{"type":"string","description":"One short question"},"choices":{"type":"array","items":{"type":"string"},"description":"2 to 4 short answers that the user can choose from"}},"required":["question","choices"]}""",
        Hint: "Use it when the request can mean different things, and the answer depends on which one.");

    /// <summary>What an assistant has, and this.</summary>
    /// <param name="wanted">What the user has written last.</param>
    /// <param name="ask">Shows the question and waits. Null: the user has skipped it, or looks at another chat.</param>
    public static IToolBox With(IToolBox others, string? wanted, Func<ChoiceQuestion, CancellationToken, Task<string?>> ask) => new Box(others, wanted, ask);

    /// <summary>Whether a model only hands the user's own question back. Qwen3 0.6B did that with three of four clear questions ("What is the capital of France?", 2027-01-01).</summary>
    public static bool IsEcho(string question, string? wanted)
    {
        var (theirs, ours) = (Words(question), Words(wanted ?? ""));
        return theirs.Count > 0 && ours.Count > 0 && theirs.Intersect(ours).Count() >= 0.8 * Math.Max(theirs.Count, ours.Count);

        static HashSet<string> Words(string text) => [.. new string([.. text.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : ' ')]).Split(' ', StringSplitOptions.RemoveEmptyEntries)];
    }

    sealed class Box(IToolBox others, string? wanted, Func<ChoiceQuestion, CancellationToken, Task<string?>> ask) : IToolBox
    {
        public Task<IReadOnlyList<ToolInfo>> ListAsync(IReadOnlyCollection<string>? only = null) => others.ListAsync(only);

        public async Task<ToolResult> UseAsync(string name, string arguments, CancellationToken stop)
        {
            if (name != Name) return await others.UseAsync(name, arguments, stop);
            if (Read(arguments) is not { } question) return new("'question' is missing: what you want to know.", Failed: true);
            if (IsEcho(question.Question, wanted)) return new("This is what the user wants from you. Do not ask it back. Answer it now.", Failed: true);
            var answer = (await ask(question, stop))?.Trim();
            return new(answer is { Length: > 0 } ? $"The user answered: {(answer.Length > LongestAnswer ? answer[..LongestAnswer] : answer)}" : "The user did not choose. Do not ask again. Go on with what is most likely, and say what you assumed.");
        }
    }

    /// <summary>Small models also write the choices as one text, or leave them out. Null: there is no question in it.</summary>
    public static ChoiceQuestion? Read(string arguments)
    {
        try
        {
            using var json = JsonDocument.Parse(arguments);
            if (json.RootElement.ValueKind != JsonValueKind.Object || !json.RootElement.TryGetProperty("question", out var asked) || Short(asked, LongestQuestion) is not { Length: > 0 } question) return null;
            var choices = !json.RootElement.TryGetProperty("choices", out var given) ? []
                : given.ValueKind == JsonValueKind.Array ? given.EnumerateArray().Select(c => Short(c, LongestChoice))
                : given.ValueKind == JsonValueKind.String ? given.GetString()!.Split(given.GetString()!.Contains('\n') ? '\n' : ',').Select(c => Cut(c, LongestChoice)) : [];
            return new(question, [.. choices.Where(c => c.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Take(MostChoices)]);
        }
        catch (JsonException) { return null; }

        static string Short(JsonElement text, int most) => text.ValueKind == JsonValueKind.String ? Cut(text.GetString()!, most) : text.ValueKind == JsonValueKind.Number ? text.GetRawText() : "";
        static string Cut(string text, int most) => text.Trim() is var all && all.Length > most ? all[..most].TrimEnd() + "..." : text.Trim();
    }
}
