using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using BrainSpawn.Brain;
using BrainSpawn.Hive;
using SpawnDev.AI;
using SpawnDev.AI.Server;

namespace BrainSpawn.Server;

/// <summary>
/// The models of the hive, for other programs. Each is on their list once, however many devices have it: "hive/qwen3:4b-q4_k_m", which is a name in Ollama's own form. The hive finds
/// the device for each question, and the program notices nothing of that.
/// </summary>
sealed class HiveModels(NativeBrain brain, HiveHome hive)
{
    const string Mark = "hive/";

    public async Task<bool> HandleAsync(string from, string method, string path, JsonElement? body, IAiServerTransport answer)
    {
        var route = path.Split('?')[0];
        if (method == "GET" && route is "/api/tags" or "/v1/models") return await brain.HandleProgramAsync(from, method, path, body, new Longer(answer, Models()));
        if (method == "POST" && HivePaths.Chats.Contains(route) && body is { ValueKind: JsonValueKind.Object } question && question.TryGetProperty("model", out var model)
            && model.ValueKind == JsonValueKind.String && model.GetString()!.StartsWith(Mark, StringComparison.Ordinal))
        {
            await AskAsync(from, route, model.GetString()![Mark.Length..], question, answer);
            return true;
        }
        return await brain.HandleProgramAsync(from, method, path, body, answer);
    }

    IEnumerable<HiveDevice> Others => hive.State.Devices.Where(d => !d.Me);

    /// <summary>Those of the devices that are here now. What an assistant has learned there is for that assistant.</summary>
    List<ModelInfo> Models() => [.. Others.Where(d => d.Here).SelectMany(d => d.Offer?.Models ?? []).Where(m => !m.Private).DistinctBy(m => m.Name)];

    bool IsPrivate(string model) => Others.Any(d => d.Offer?.Models.Exists(m => m.Private && m.Name.Equals(model, StringComparison.OrdinalIgnoreCase)) == true);

    async Task AskAsync(string from, string path, string model, JsonElement question, IAiServerTransport answer)
    {
        var changed = JsonNode.Parse(question.GetRawText())!.AsObject();
        changed["model"] = model;
        var body = changed.ToJsonString();
        var (failed, why, status) = (new List<string>(), $"model '{Mark}{model}' not found", 404);
        while (!IsPrivate(model) && await hive.ChooseAsync(model, failed, answer.Aborted) is { } device)
        {
            if (device.Length == 0)
            {
                using var own = JsonDocument.Parse(body);
                await brain.HandleProgramAsync(from, "POST", path, own.RootElement, answer);
                return;
            }
            var (frames, begun) = (Channel.CreateUnbounded<AiWireFrame>(), false);
            using var over = CancellationTokenSource.CreateLinkedTokenSource(answer.Aborted);
            var asking = AskThereAsync();
            try
            {
                await foreach (var frame in frames.Reader.ReadAllAsync())
                {
                    // Before the first word another device can take over: this one no longer lends the model, or its chip has no room. What is wrong with the question itself, the program has to know.
                    if (!begun && (frame.T == "error" || frame is { T: "json", Status: 403 or 404 or 409 or >= 500 })) { (why, status) = (Sentence(frame), Math.Max(400, frame.Status)); continue; }
                    begun |= frame.T != "end";
                    await WriteAsync(answer, frame, begun);
                }
            }
            finally { over.Cancel(); }
            if (await asking is { } broken)
            {
                if (begun) throw new IOException(broken);
                (why, status) = (broken, 502);
            }
            if (begun) return;
            failed.Add(device);

            async Task<string?> AskThereAsync()
            {
                try { await hive.RelayAsync(device, "POST", path, body, frame => frames.Writer.TryWrite(frame), over.Token); return null; }
                catch (OperationCanceledException) { return null; }
                catch (IOException ex) { return ex.Message; }
                finally { frames.Writer.Complete(); }
            }
        }
        object said = path.StartsWith("/v1/messages", StringComparison.Ordinal) ? new { type = "error", error = new { type = status == 404 ? "not_found_error" : "api_error", message = why } }
            : path.StartsWith("/v1/", StringComparison.Ordinal) ? new { error = new { message = why, type = status == 404 ? "not_found_error" : "server_error" } }
            : new { error = why };
        await answer.WriteJsonAsync(status, said);
    }

    static string Sentence(AiWireFrame frame)
    {
        try
        {
            if (JsonNode.Parse(frame.Data ?? "{}") is JsonObject all && all["error"] is { } error) return error is JsonObject inner ? inner["message"]?.ToString() ?? inner.ToJsonString() : error.ToString();
        }
        catch (JsonException) { }
        return frame.Data ?? "The other device gave no answer.";
    }

    static Task WriteAsync(IAiServerTransport answer, AiWireFrame frame, bool begun) => frame.T switch
    {
        "start" => answer.StartEventStreamAsync(frame.Kind == "sse" ? AiEventStreamKind.Sse : AiEventStreamKind.Ndjson),
        "event" => answer.WriteEventAsync(frame.Name, Json(frame.Data)),
        "raw" => answer.WriteRawAsync(frame.Data ?? ""),
        "json" => answer.WriteJsonAsync(frame.Status, Json(frame.Data)),
        "text" => answer.WriteTextAsync(frame.Status, frame.Data ?? ""),
        "error" => throw new IOException(frame.Data),
        _ => Task.CompletedTask,
    };

    static JsonElement Json(string? data)
    {
        using var json = JsonDocument.Parse(data ?? "{}");
        return json.RootElement.Clone();
    }

    /// <summary>The engine's own list, and what the hive has.</summary>
    sealed class Longer(IAiServerTransport answer, List<ModelInfo> more) : IAiServerTransport
    {
        public CancellationToken Aborted => answer.Aborted;

        public Task WriteJsonAsync(int statusCode, object payload)
        {
            var all = JsonSerializer.SerializeToNode(payload)!.AsObject();
            foreach (var model in more)
            {
                var name = Mark + model.Name;
                if (all["models"] is JsonArray tags) tags.Add(new JsonObject
                {
                    ["name"] = name, ["model"] = name, ["modified_at"] = "2026-01-01T00:00:00Z", ["size"] = model.Bytes, ["digest"] = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(name))).ToLowerInvariant(),
                    ["details"] = new JsonObject { ["parent_model"] = "", ["format"] = "gguf", ["family"] = "", ["families"] = new JsonArray(), ["parameter_size"] = "", ["quantization_level"] = "" },
                });
                else if (all["data"] is JsonArray data) data.Add(new JsonObject { ["id"] = name, ["object"] = "model", ["created"] = 0, ["owned_by"] = "hive" });
            }
            return answer.WriteJsonAsync(statusCode, all);
        }

        public Task WriteJsonAsync(int statusCode, object payload, IReadOnlyDictionary<string, string> headers) => WriteJsonAsync(statusCode, payload);
        public Task WriteTextAsync(int statusCode, string text) => answer.WriteTextAsync(statusCode, text);
        public Task StartEventStreamAsync(AiEventStreamKind kind) => answer.StartEventStreamAsync(kind);
        public Task WriteEventAsync(string? eventName, object payload) => answer.WriteEventAsync(eventName, payload);
        public Task WriteRawAsync(string text) => answer.WriteRawAsync(text);
    }
}
