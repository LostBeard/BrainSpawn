using BrainSpawn.Brain;
using SpawnDev.Hive.Planning;

namespace BrainSpawn.Hive;

/// <summary>
/// Where an answer is there soonest, when several devices have the model. The rules are those of SpawnDev.Hive's planner: how long an answer takes there, how many questions
/// wait before it, and whether the model is in memory already. Every device chooses for itself, just before it asks, so nobody has to be in charge.
/// </summary>
public static class HiveChoice
{
    const double Answer = 200; // tokens of an ordinary one
    const double BytesPerSecond = 10e9; // that a computer with a graphics card reads of a model: every byte once for a token

    /// <param name="devices">Those that have the model and can be asked now, by id. At least one.</param>
    /// <returns>The id.</returns>
    public static string Of(string model, long bytes, IReadOnlyCollection<(string Id, DeviceWork Work)> devices)
    {
        var skill = new HiveSkill(model, [new(model, bytes)]);
        var peers = devices.Select(d => new HivePeerState(d.Id, "", long.MaxValue / 2, d.Work.Loaded.Contains(model) ? [new(model, bytes)] : [], [model], d.Work.Waiting,
            d.Work.Speeds.TryGetValue(model, out var speed) && speed > 0 ? new Dictionary<string, double> { [model] = Answer / speed } : null, d.Work.Power));
        var plan = HivePlanner.Plan(new([.. peers], [new(skill, 0.001, Answer * bytes / BytesPerSecond)]), new() { MaxReplicas = 1 });
        return plan.Placement[model][0];
    }
}
