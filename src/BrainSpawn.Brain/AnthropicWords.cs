using System.Diagnostics;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using SpawnDev.AI;

namespace BrainSpawn.Brain;

/// <summary>A chat in the words of Anthropic's /v1/messages (Plans/outside-providers.md).</summary>
public static class AnthropicWords
{
    /// <summary>Of the protocol. This one knows no temperature and no other choice of words: the models choose for themselves.</summary>
    public const string Version = "2026-10-21";

    const int Short = 8192; // an answer that every model may give
    static readonly JsonWriterOptions Plain = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <param name="think">The model is to think first, and to tell in short what it thinks. Newer models think anyway when they find it useful, without telling.</param>
    /// <param name="bare">With a short answer, for a model that refused a long one.</param>
    public static string Question(string model, IReadOnlyList<AiChatMessage> messages, AiGenerationOptions options, IReadOnlyList<string>? tools, bool bare = false, bool think = false)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer, Plain))
        {
            json.WriteStartObject();
            json.WriteString("model", model);
            json.WriteBoolean("stream", true);
            json.WriteNumber("max_tokens", bare ? Short : options.MaxOutputTokens + (think ? 0 : ModelCatalogue.LongestThought)); // thoughts count, also those that nobody asked for
            if (think)
            {
                json.WriteStartObject("thinking");
                json.WriteString("type", "adaptive");
                json.WriteString("display", "summarized");
                json.WriteEndObject();
            }
            json.WriteStartObject("cache_control"); // a chat is sent again with each question: what was read shortly before costs a tenth
            json.WriteString("type", "ephemeral");
            json.WriteEndObject();
            if (options.Stops?.Where(s => !string.IsNullOrWhiteSpace(s)).ToList() is { Count: > 0 } stops)
            {
                json.WriteStartArray("stop_sequences");
                foreach (var text in stops) json.WriteStringValue(text);
                json.WriteEndArray();
            }
            var system = string.Join("\n\n", messages.Where(m => m.Role == "system" && m.Content.Length > 0).Select(m => m.Content)); // not every model takes one in the middle
            if (system.Length > 0) json.WriteString("system", system);
            if (tools is { Count: > 0 })
            {
                json.WriteStartArray("tools");
                foreach (var tool in tools) Write(json, tool);
                json.WriteEndArray();
            }
            json.WriteStartArray("messages");
            var (calls, first) = (0, true);
            string? open = null; // the call whose result has to come next
            foreach (var m in messages)
            {
                if (m.Role == "system" || m.Content.Length == 0 && m.Pictures is not { Count: > 0 }) continue; // an empty one is refused
                if (first && m.Role == "assistant") // a greeting: here the user always begins
                {
                    json.WriteStartObject();
                    json.WriteString("role", "user");
                    json.WriteString("content", "Begin.");
                    json.WriteEndObject();
                }
                first = false;
                json.WriteStartObject();
                json.WriteString("role", m.Role);
                json.WriteStartArray("content");
                if (open is not null && m.Role == "user" && OpenAiWords.Result(m.Content) is { } result)
                {
                    json.WriteStartObject();
                    json.WriteString("type", "tool_result");
                    json.WriteString("tool_use_id", open);
                    json.WriteString("content", result);
                    json.WriteEndObject();
                    open = null;
                }
                else if (m.Role == "assistant" && OpenAiWords.Call(m.Content) is var (before, name, arguments))
                {
                    if (!string.IsNullOrWhiteSpace(before)) Text(json, before);
                    open = $"call_{++calls}";
                    json.WriteStartObject();
                    json.WriteString("type", "tool_use");
                    json.WriteString("id", open);
                    json.WriteString("name", name);
                    json.WritePropertyName("input");
                    json.WriteRawValue(arguments);
                    json.WriteEndObject();
                }
                else
                {
                    foreach (var picture in m.Pictures ?? [])
                    {
                        json.WriteStartObject();
                        json.WriteString("type", "image");
                        json.WriteStartObject("source");
                        json.WriteString("type", "base64");
                        json.WriteString("media_type", OpenAiWords.KindOf(picture.File!));
                        json.WriteString("data", Convert.ToBase64String(picture.File!));
                        json.WriteEndObject();
                        json.WriteEndObject();
                    }
                    if (m.Content.Length > 0) Text(json, m.Content);
                }
                json.WriteEndArray();
                json.WriteEndObject();
            }
            json.WriteEndArray();
            json.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.ToArray());

        static void Text(Utf8JsonWriter json, string text)
        {
            json.WriteStartObject();
            json.WriteString("type", "text");
            json.WriteString("text", text);
            json.WriteEndObject();
        }
    }

    /// <summary>The app describes its tools in OpenAI's words.</summary>
    static void Write(Utf8JsonWriter json, string tool)
    {
        using var read = JsonDocument.Parse(tool);
        var function = read.RootElement.GetProperty("function");
        json.WriteStartObject();
        json.WriteString("name", function.GetProperty("name").GetString());
        if (function.TryGetProperty("description", out var description)) json.WriteString("description", description.GetString());
        json.WritePropertyName("input_schema");
        if (function.TryGetProperty("parameters", out var parameters)) parameters.WriteTo(json); else json.WriteRawValue("""{"type":"object","properties":{}}""");
        json.WriteEndObject();
    }

    /// <summary>Takes an answer apart, line by line as it comes (server-sent events).</summary>
    public sealed class Answer(Action<string>? onThought, Action<string> onText, Action<AiChatUsage> onUsage, Action<AiToolCall>? onCall) : IAnswerReader
    {
        readonly Stopwatch _clock = Stopwatch.StartNew();
        readonly SortedDictionary<int, (string Name, StringBuilder Arguments)> _calls = [];
        int _read, _written;
        double _first;
        bool _over, _calling;

        public string? Reason { get; private set; }

        public bool Read(string line)
        {
            if (!line.StartsWith("data:", StringComparison.Ordinal)) return _over;
            using var frame = JsonDocument.Parse(line.AsMemory(5).Trim());
            var root = frame.RootElement;
            switch (OpenAiWords.Text(root, "type"))
            {
                case "error":
                    throw new HttpRequestException((root.TryGetProperty("error", out var error) ? OpenAiWords.Words(error) : null) ?? "The provider broke off the answer.");
                case "message_start" when root.TryGetProperty("message", out var message) && message.TryGetProperty("usage", out var usage):
                    Count(usage);
                    break;
                case "content_block_start" when root.TryGetProperty("content_block", out var block) && OpenAiWords.Text(block, "type") == "tool_use":
                    Began();
                    _calls[OpenAiWords.Number(root, "index")] = (OpenAiWords.Text(block, "name") ?? "", new());
                    break;
                case "content_block_delta" when root.TryGetProperty("delta", out var delta):
                    if (OpenAiWords.Text(delta, "thinking") is { } thought) { Began(); onThought?.Invoke(thought); }
                    if (OpenAiWords.Text(delta, "text") is { } text) { Began(); onText(text); }
                    if (OpenAiWords.Text(delta, "partial_json") is { } piece && _calls.TryGetValue(OpenAiWords.Number(root, "index"), out var call)) call.Arguments.Append(piece);
                    break;
                case "message_delta":
                    if (root.TryGetProperty("usage", out var counted)) Count(counted);
                    if (!root.TryGetProperty("delta", out var end) || OpenAiWords.Text(end, "stop_reason") is not { } reason) break;
                    if (reason == "refusal")
                        throw new HttpRequestException(end.TryGetProperty("stop_details", out var details) && details.ValueKind == JsonValueKind.Object && OpenAiWords.Text(details, "explanation") is { } why
                            ? $"The provider declined to answer this. It says: {why}" : "The provider declined to answer this.");
                    (Reason, _calling) = (reason is "max_tokens" or "model_context_window_exceeded" ? "length" : "stop", reason == "tool_use");
                    break;
                case "message_stop":
                    End();
                    return true;
            }
            return false;
        }

        public void End()
        {
            if (_over) return;
            _over = true;
            if (Reason is null) return; // cut off
            if (_calling) foreach (var (name, arguments) in _calls.Values) onCall?.Invoke(new(name, arguments.Length == 0 ? "{}" : arguments.ToString())); // only whole ones
            var all = _clock.Elapsed.TotalMilliseconds;
            if (_written > 0) onUsage(new(_read, _written, new(0, _first, Math.Max(0, all - _first), all)));
        }

        /// <summary>Each message has the sum so far, and not each has both. What was read before is counted apart.</summary>
        void Count(JsonElement usage)
        {
            _read = Math.Max(_read, OpenAiWords.Number(usage, "input_tokens") + OpenAiWords.Number(usage, "cache_read_input_tokens") + OpenAiWords.Number(usage, "cache_creation_input_tokens"));
            _written = Math.Max(_written, OpenAiWords.Number(usage, "output_tokens"));
        }

        void Began() { if (_first == 0) _first = _clock.Elapsed.TotalMilliseconds; }
    }
}
