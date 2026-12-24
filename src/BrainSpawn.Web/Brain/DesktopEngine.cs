using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using BrainSpawn.Brain;
using SpawnDev.AI;
using SpawnDev.SpawnJS;
using SpawnDev.SpawnJS.JSObjects;

namespace BrainSpawn.Web.Brain;

/// <summary>Models in the desktop app around this page, on CUDA or OpenCL. It is asked in Ollama's words, the same ones other programs use.</summary>
public sealed class DesktopEngine(SpawnJSRuntime js) : IEngine, IDisposable
{
    readonly HttpClient _http = new() { BaseAddress = new Uri(js.AppBaseUri), Timeout = Timeout.InfiniteTimeSpan }; // the first answer waits for a download

    async Task<BrainState> StateAsync() => await _http.GetFromJsonAsync("brain/models", BrainJson.Default.BrainState) ?? throw new HttpRequestException("The desktop app gave no answer.");

    public async Task<EngineState> LookAsync()
    {
        var state = await StateAsync();
        return new(null, state.Large, state.Device, state.Memory);
    }

    public async Task<Dictionary<string, ModelState>> OnDeviceAsync() => (await StateAsync()).Models.ToDictionary(m => m.Name);

    public async Task<Shortage?> ShortageAsync(ModelInfo model) => (await StateAsync()).Models.FirstOrDefault(m => m.Name == model.Name) switch
    {
        { TooLarge: true } => Shortage.Memory,
        { Fits: false } => Shortage.Disk,
        _ => null,
    };

    public async Task<string> AskAsync(ModelInfo model, IReadOnlyList<AiChatMessage> messages, AiGenerationOptions options, Action<string>? onThought, Action<string> onText, Action<AiChatUsage> onUsage, CancellationToken stop, IReadOnlyList<string>? tools = null, Action<AiToolCall>? onCall = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "brain/ai/api/chat") { Content = new StringContent(Request(model, messages, options, onThought is not null, tools), Encoding.UTF8, "application/json") };
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stop);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(stop));
        while (await reader.ReadLineAsync(stop) is { } line)
        {
            if (line.Length == 0) continue;
            using var frame = JsonDocument.Parse(line);
            var root = frame.RootElement;
            if (root.TryGetProperty("error", out var error)) throw new HttpRequestException(error.ToString());
            if (root.TryGetProperty("message", out var message))
            {
                if (message.TryGetProperty("thinking", out var thinking) && thinking.GetString() is { Length: > 0 } thought) onThought?.Invoke(thought);
                if (message.GetProperty("content").GetString() is { Length: > 0 } text) onText(text);
                if (message.TryGetProperty("tool_calls", out var calls))
                    foreach (var call in calls.EnumerateArray()) onCall?.Invoke(new(call.GetProperty("function").GetProperty("name").GetString()!, call.GetProperty("function").GetProperty("arguments").GetRawText()));
            }
            if (!root.GetProperty("done").GetBoolean()) continue;
            onUsage(new AiChatUsage((int)Number(root, "prompt_eval_count"), (int)Number(root, "eval_count"),
                new AiChatTimings(Number(root, "load_duration") / 1e6, Number(root, "prompt_eval_duration") / 1e6, Number(root, "eval_duration") / 1e6, Number(root, "total_duration") / 1e6)));
            return root.TryGetProperty("done_reason", out var reason) ? reason.GetString() ?? "stop" : "stop";
        }
        throw new HttpRequestException(response.IsSuccessStatusCode ? "The answer broke off." : $"The desktop app answered {(int)response.StatusCode}.");
    }

    static double Number(JsonElement root, string name) => root.TryGetProperty(name, out var value) ? value.GetDouble() : 0;

    static string Request(ModelInfo model, IReadOnlyList<AiChatMessage> messages, AiGenerationOptions options, bool think, IReadOnlyList<string>? tools)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteString("model", model.Name);
            json.WriteBoolean("think", think);
            json.WriteStartArray("messages");
            foreach (var m in messages)
            {
                json.WriteStartObject();
                json.WriteString("role", m.Role);
                json.WriteString("content", m.Content);
                json.WriteEndObject();
            }
            json.WriteEndArray();
            if (tools is { Count: > 0 })
            {
                json.WriteStartArray("tools");
                foreach (var tool in tools) json.WriteRawValue(tool);
                json.WriteEndArray();
            }
            json.WriteStartObject("options");
            json.WriteNumber("num_predict", options.MaxOutputTokens);
            json.WriteNumber("temperature", options.Temperature);
            json.WriteNumber("top_p", options.TopP);
            json.WriteNumber("repeat_penalty", options.RepetitionPenalty);
            if (options.Stops is { Length: > 0 } stops)
            {
                json.WriteStartArray("stop");
                foreach (var text in stops) json.WriteStringValue(text);
                json.WriteEndArray();
            }
            json.WriteEndObject();
            json.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    public async Task<string> HearAsync(Float32Array sound, string language)
    {
        using var response = await js.Fetch(js.AppBaseUri + $"brain/hear?rate={Chat.Dictation.Rate}&language={Uri.EscapeDataString(language)}", new FetchOptions { Method = "POST", Body = sound });
        var text = await response.Text();
        return response.Ok ? text : throw new IOException(text is { Length: > 0 } ? text : $"The app answered {response.Status}.");
    }

    public async Task<AiProgress?> ProgressAsync()
    {
        try { return await _http.GetFromJsonAsync("brain/ai/ai/progress", EngineJson.Default.AiProgress); }
        catch (Exception ex) when (ex is HttpRequestException or JsonException) { return null; } // no information is no failure
    }

    public Task AddAsync(ModelInfo model) => TellAsync(_http.PostAsJsonAsync("brain/models", model, BrainJson.Default.ModelInfo));
    public Task DownloadAsync(ModelInfo model) => TellAsync(_http.PostAsync("brain/models/download?name=" + Uri.EscapeDataString(model.Name), null));
    public Task StopDownloadAsync(ModelInfo model) => TellAsync(_http.DeleteAsync("brain/models/download?name=" + Uri.EscapeDataString(model.Name)));
    public Task DeleteAsync(ModelInfo model) => TellAsync(_http.DeleteAsync("brain/models?name=" + Uri.EscapeDataString(model.Name)));

    static async Task TellAsync(Task<HttpResponseMessage> request)
    {
        using var response = await request;
        if (!response.IsSuccessStatusCode) throw new IOException(await response.Content.ReadAsStringAsync() is { Length: > 0 } sentence ? sentence : $"The app answered {(int)response.StatusCode}.");
    }

    public void Dispose() => _http.Dispose();
}

[System.Text.Json.Serialization.JsonSerializable(typeof(AiProgress))]
sealed partial class EngineJson : System.Text.Json.Serialization.JsonSerializerContext;
