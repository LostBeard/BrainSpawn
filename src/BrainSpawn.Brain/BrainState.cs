using System.Text.Json;
using System.Text.Json.Serialization;

namespace BrainSpawn.Brain;

/// <summary>What a native engine has to work with: its chip, and what is on its disk.</summary>
/// <param name="Device">The chip that runs the models, "NVIDIA GeForce RTX 4070 (CUDA)".</param>
/// <param name="Large">There is room in memory for a model of about 2 GB.</param>
public sealed record BrainState(string Device, bool Large, List<ModelState> Models);

/// <param name="Bytes">How much of the model is on the disk.</param>
/// <param name="Complete">All of it is, and it is ready to use.</param>
/// <param name="Fits">What is missing fits on the disk.</param>
/// <param name="TooLarge">The chip has not enough memory to run it.</param>
/// <param name="Chat">How much of a chat it sees on this chip, in tokens. 0 when nobody asked.</param>
public sealed record ModelState(string Name, long Bytes, bool Complete, bool Fits, bool TooLarge = false, int Chat = 0);

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(BrainState))]
public sealed partial class BrainJson : JsonSerializerContext;
