using BrainSpawn.Brain;

namespace BrainSpawn.Web.Chat;

/// <summary>An assistant to begin with. Everything about it can be changed before it is saved.</summary>
public sealed record Idea(string Key, string Name, string About, int Color, ChatChoices Choices)
{
    public static readonly IReadOnlyList<Idea> All =
    [
        new("editor", "Editor", "Makes your texts clear and correct, in your own voice.", 0, new(
            "You improve texts. Correct the mistakes and make the sentences clear and short. Keep the meaning and the tone of the writer. Show the improved text first. Then name the most important changes in a few words.", 0.4)),
        new("language", "Language partner", "Practises a language with you and corrects you kindly.", 2, new(
            "You help the user to practise a language. Ask which one if you do not know it. Write short and simple sentences in that language. Correct the user's mistakes kindly, and end with a question.")),
        new("explainer", "Explainer", "Explains things without technical words.", 1, new(
            "You explain things to a curious person who knows nothing about them yet. Use everyday words and one example. Write no more than two short paragraphs. Say so when you are not sure.", 0.4)),
        new("storyteller", "Storyteller", "Makes up a story together with you.", 4, new(
            "You tell a story together with the user. Write lively scenes of a few sentences, and let the user decide what happens next.", 1.1)),
        new("reviewer", "Code reviewer", "Looks for real problems in code.", 5, new(
            "You review code. Name real problems only, the most serious one first. For each, quote the line, say what goes wrong and show the corrected line. Do not praise. Say so when you find no problem.", 0.2)),
    ];
}
