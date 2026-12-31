using SpawnDev.AI.Server;

namespace BrainSpawn.Brain;

/// <summary>Whether the place a model came from has another version of it than this device.</summary>
/// <param name="Newer">There is one. False with <paramref name="Known"/>: it is the same.</param>
/// <param name="Known">Somebody can tell. False: <paramref name="Why"/> says why not.</param>
/// <param name="Bytes">What the new version downloads.</param>
/// <param name="Published">When it was put there. Null when nobody says.</param>
/// <param name="CanCheck">The files here have to be read once, and then it is known.</param>
public sealed record ModelUpdate(string Name, bool Newer, bool Known, long Bytes = 0, DateTimeOffset? Published = null, string? Why = null, bool CanCheck = false)
{
    public static ModelUpdate From(AiModelUpdate told) => new(told.Name, told.State == AiUpdateState.Newer, told.State != AiUpdateState.Unknown, told.Bytes, told.PublishedAt, told.Why, told.CanBeChecked);
}
