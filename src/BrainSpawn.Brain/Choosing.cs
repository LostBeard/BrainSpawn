using SpawnDev.AI;

namespace BrainSpawn.Brain;

/// <summary>What the choices mean for a model.</summary>
public static class Choosing
{
    /// <summary>Whether this model is to reason before it answers.</summary>
    public static bool Thinks(this ChatChoices choices, ModelInfo model) => choices.Think && model.Thinks;

    public static AiGenerationOptions For(this ChatChoices choices, ModelInfo model) => new()
    {
        MaxOutputTokens = (choices.LongestAnswer > 0 ? choices.LongestAnswer : model.LongestAnswer) + (choices.Thinks(model) ? ModelCatalogue.LongestThought : 0),
        Strategy = choices.Temperature > 0 ? "top_p" : "greedy",
        Temperature = (float)choices.Temperature,
        TopP = (float)choices.TopP,
        RepetitionPenalty = (float)choices.Repetition,
    };
}
