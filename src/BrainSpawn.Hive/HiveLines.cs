using System.Text.Json;
using SpawnDev.AI;

namespace BrainSpawn.Hive;

/// <summary>Another device's answer as lines of JSON, as Ollama writes one: what the app reads from its own engine too.</summary>
public static class HiveLines
{
    /// <summary>The line in this piece of an answer. Null when there is none. What went wrong is a line with an "error" in it.</summary>
    public static string? From(AiWireFrame frame) => frame switch
    {
        { T: "event" } => frame.Data,
        { T: "json", Status: < 400 } => frame.Data,
        { T: "json", Data: { } data } when data.Contains("\"error\"") => data,
        { T: "json" or "text" or "error" } => JsonSerializer.Serialize(new(frame.Data ?? $"The other device answered {frame.Status}."), CounterJson.Default.Refusal),
        _ => null,
    };
}
