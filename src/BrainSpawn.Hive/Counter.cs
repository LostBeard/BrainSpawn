using System.Text.Json;
using SpawnDev.AI;
using SpawnDev.AI.Server;

namespace BrainSpawn.Hive;

/// <summary>The models of this device, for the others.</summary>
public interface ILender
{
    /// <summary>What it says of itself. Called again and again, so it must not wake the chip.</summary>
    Task<DeviceOffer> OfferAsync();

    /// <summary>Answers a request in Ollama's words, for a model that was offered.</summary>
    /// <param name="from">The device that asks, by name.</param>
    Task ServeAsync(string from, string method, string path, string? body, Action<AiWireFrame> onFrame, CancellationToken stop);
}

/// <summary>
/// Where another device of the hive asks for something. It gets what is listed here and nothing else: no lists of files, no downloads, no tools.
/// </summary>
/// <param name="offer">What this device offers now.</param>
/// <param name="changed">Ends when that may have changed.</param>
sealed class Counter(string from, ILender lender, Func<Task<DeviceOffer>> offer, Func<Task> changed) : IAiFrameChannel
{
    public const string Offer = "/hive/offer";
    static readonly TimeSpan Look = TimeSpan.FromSeconds(30); // a model may have come or gone without a word
    static readonly HashSet<(string, string)> Open = [("POST", "/api/chat"), ("GET", "/ai/progress")];

    public async Task SendAsync(string method, string path, string? bodyJson, Action<AiWireFrame> onFrame, CancellationToken ct = default)
    {
        if ((method, path) == ("GET", Offer)) await TellAsync(onFrame, ct);
        else if (!Open.Contains((method, path))) Refuse(404, "This is not for other devices.");
        else if (await offer() is not { Lends: true } now) Refuse(403, "That device does not lend its models at the moment.");
        else if (method == "POST" && !now.Models.Any(m => m.Name == ModelOf(bodyJson))) Refuse(404, "That model is no longer on the other device.");
        else await lender.ServeAsync(from, method, path, bodyJson, onFrame, ct);

        void Refuse(int status, string sentence) => onFrame(new() { T = "json", Status = status, Data = JsonSerializer.Serialize(new(sentence), CounterJson.Default.Refusal) });
    }

    static string? ModelOf(string? body)
    {
        if (string.IsNullOrEmpty(body)) return null;
        using var json = JsonDocument.Parse(body);
        return json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty("model", out var model) && model.ValueKind == JsonValueKind.String ? model.GetString() : null;
    }

    /// <summary>Says what is offered, and again whenever that changes, until the other one goes.</summary>
    async Task TellAsync(Action<AiWireFrame> onFrame, CancellationToken stop)
    {
        onFrame(new() { T = "start", Kind = "ndjson" });
        string? told = null;
        while (!stop.IsCancellationRequested)
        {
            var change = changed(); // before the look: what changes during it is seen in the next one
            var now = JsonSerializer.Serialize(await offer(), HiveJson.Default.DeviceOffer);
            if (now != told) onFrame(new() { T = "event", Data = told = now });
            try { await Task.WhenAny(change, Task.Delay(Look, stop)); } catch (OperationCanceledException) { }
        }
        onFrame(new() { T = "end" });
    }
}

sealed record Refusal(string Error);

[System.Text.Json.Serialization.JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[System.Text.Json.Serialization.JsonSerializable(typeof(Refusal))]
sealed partial class CounterJson : System.Text.Json.Serialization.JsonSerializerContext;
