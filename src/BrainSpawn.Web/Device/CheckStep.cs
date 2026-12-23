using System.Text.Json.Serialization;

namespace BrainSpawn.Web.Device;

[JsonConverter(typeof(JsonStringEnumConverter<StepState>))]
public enum StepState
{
    Waiting, Running, Passed,
    /// <summary>The browser does not offer this. Not an error.</summary>
    Missing,
    Failed,
    /// <summary>It did not work here, but that does not prove that it cannot.</summary>
    Unclear,
    /// <summary>The page went away while this step ran: closed, reloaded, or killed by the browser or the system.</summary>
    Interrupted,
}

/// <summary>One step of the device check and what it found.</summary>
public sealed class CheckStep
{
    public required string Id { get; init; }
    public required string Title { get; init; }
    public StepState State { get; set; } = StepState.Waiting;
    public string Detail { get; set; } = "";
    [JsonIgnore] public bool Done => State is not (StepState.Waiting or StepState.Running);
}

/// <summary>What is kept in the browser between visits, so that a step that kills the page is known afterwards.</summary>
public sealed class CheckRecord
{
    public string Build { get; set; } = "";
    public string StartedUtc { get; set; } = "";
    public List<CheckStep> Steps { get; set; } = [];
}

[JsonSerializable(typeof(CheckRecord))]
sealed partial class CheckJson : JsonSerializerContext;
