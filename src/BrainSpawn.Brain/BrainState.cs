using System.Text.Json;
using System.Text.Json.Serialization;
using SpawnDev.AI;

namespace BrainSpawn.Brain;

/// <summary>What a native engine has to work with: its chip, and what is on its disk.</summary>
/// <param name="Device">The chip that runs the models, "NVIDIA GeForce RTX 4070 (CUDA)".</param>
/// <param name="Large">There is room in memory for a model of about 2 GB.</param>
public sealed record BrainState(string Device, bool Large, List<ModelState> Models, long Memory = 0)
{
    /// <summary><see cref="Device"/> when no graphics chip is used.</summary>
    public const string Processor = "the processor";

    /// <summary>The computer's own memory, in bytes. 0: unknown.</summary>
    public long Ram { get; init; }

    /// <summary>What is free on the disk where the models are, in bytes.</summary>
    public long Free { get; init; }

    /// <summary>A download brings <see cref="ModelInfo.Drafts"/> as well, because models write faster with it on this chip.</summary>
    public bool Drafts { get; init; }
}

/// <param name="Bytes">How much of the model is on the disk.</param>
/// <param name="Complete">All of it is, and it is ready to use.</param>
/// <param name="Fits">What is missing fits on the disk.</param>
/// <param name="TooLarge">It needs more memory than the chip has for models: by what it took there before, or by an estimate until it was loaded once. A warning: whoever wants to can try it.</param>
/// <param name="Chat">How much of a chat it sees on this chip, in tokens. 0 when nobody asked.</param>
/// <param name="Owner">The other program whose file it is, "Ollama" for example. Null when BrainSpawn downloaded it or would.</param>
/// <param name="Other">All about it when it is not one of <see cref="ModelCatalogue.All"/>.</param>
/// <param name="WhyNot">Why this file, which somebody else has put here, does not run. Then it is not <paramref name="Complete"/> either: nothing may offer it.</param>
/// <param name="Download">While it is being downloaded, and after that has failed.</param>
public sealed record ModelState(string Name, long Bytes, bool Complete, bool Fits, bool TooLarge = false, int Chat = 0, string? Owner = null, ModelInfo? Other = null, JobState? Download = null, string? WhyNot = null)
{
    /// <summary>The length of chat it should have, when there was no room for that and <see cref="Chat"/> is shorter. 0: it has what it should.</summary>
    public int NoRoomFor { get; init; }

    /// <summary>It can be shown pictures now: the part of it that sees is here, too.</summary>
    public bool Sees { get; init; }

    /// <summary>It is here, but came without <see cref="ModelInfo.Drafts"/>, and would write faster with it on this chip.</summary>
    public bool LacksDrafts { get; init; }

    /// <summary>What the user has chosen for it. Null: nothing, all of it is automatic.</summary>
    public ModelChoice? Choice { get; init; }

    /// <summary>What it runs with. Null: it is not in memory.</summary>
    public ModelRun? Run { get; init; }

    /// <summary>In a browser: a file of the user, which is read where it is.</summary>
    public bool Linked { get; init; }

    /// <summary>What keeps that file from being read right now, in words. Null: nothing.</summary>
    public string? Locked { get; init; }
}

/// <summary>What a name means in Ollama's registry.</summary>
/// <param name="WhyNot">Why it does not run here. Null: it can be downloaded.</param>
public sealed record OllamaFind(ModelInfo Model, Works Works, string? WhyNot);

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(BrainState))]
[JsonSerializable(typeof(List<ModelInfo>))]
[JsonSerializable(typeof(Dictionary<string, RealSize>))]
[JsonSerializable(typeof(ModelChoice))]
[JsonSerializable(typeof(ModelUpdate))]
[JsonSerializable(typeof(List<ModelUpdate>))]
[JsonSerializable(typeof(List<Measured>))]
[JsonSerializable(typeof(OllamaFind))]
[JsonSerializable(typeof(ActivityState))]
[JsonSerializable(typeof(List<Assistant>))]
[JsonSerializable(typeof(List<SavedSkill>))]
[JsonSerializable(typeof(ScheduledTask))]
[JsonSerializable(typeof(TaskResults))]
[JsonSerializable(typeof(List<TaskState>))]
[JsonSerializable(typeof(TaskCopy))]
[JsonSerializable(typeof(JsonElement))]
[JsonSerializable(typeof(List<AiMemoryEntry>))]
[JsonSerializable(typeof(MemoryChange))]
[JsonSerializable(typeof(List<ToolServer>))]
[JsonSerializable(typeof(List<Provider>))]
[JsonSerializable(typeof(List<ProviderModel>))]
[JsonSerializable(typeof(List<ToolInfo>))]
[JsonSerializable(typeof(ToolServerState))]
[JsonSerializable(typeof(SignInPage))]
[JsonSerializable(typeof(ToolCall))]
[JsonSerializable(typeof(List<string>))]
[JsonSerializable(typeof(ToolResult))]
[JsonSerializable(typeof(PageWish))]
[JsonSerializable(typeof(SearchSettings))]
[JsonSerializable(typeof(WebRules))]
[JsonSerializable(typeof(WorkshopState))]
[JsonSerializable(typeof(Creation))]
[JsonSerializable(typeof(SchoolState))]
[JsonSerializable(typeof(LessonExamples))]
[JsonSerializable(typeof(Recipe))]
[JsonSerializable(typeof(RecipeSeed))]
[JsonSerializable(typeof(RecipeResult))]
[JsonSerializable(typeof(Dictionary<string, string>))]
[JsonSerializable(typeof(List<string>))]
[JsonSerializable(typeof(List<float[]>))]
[JsonSerializable(typeof(List<SaidPart>))]
[JsonSerializable(typeof(List<Mark>))]
[JsonSerializable(typeof(List<SpawnDev.AI.Server.AiTrainingPreview>))]
public sealed partial class BrainJson : JsonSerializerContext;
