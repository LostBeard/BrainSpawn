using System.Diagnostics;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using SpawnDev.AI;

namespace BrainSpawn.Brain;

/// <summary>Takes an answer apart as it comes. A tool's call comes in pieces, and is passed on when it is whole.</summary>
public interface IAnswerReader
{
    /// <summary>"stop", or "length" at the limit. Null before the end.</summary>
    string? Reason { get; }

    /// <summary>True when nothing comes any more.</summary>
    bool Read(string line);

    /// <summary>The connection is at its end.</summary>
    void End();
}

/// <summary>A chat in the words of OpenAI's /v1/chat/completions, which most providers and servers understand: vLLM, llama.cpp, LM Studio, OpenRouter and OpenAI itself (Plans/outside-providers.md).</summary>
public static class OpenAiWords
{
    const string CallBegins = "<tool_call>\n", CallEnds = "\n</tool_call>", ResultBegins = "<tool_response>\n", ResultEnds = "\n</tool_response>"; // as Tools.Told writes them
    static readonly JsonWriterOptions Plain = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <param name="think">The model is to think first. Without it the model does as it is used to.</param>
    /// <param name="bare">Only what every model takes: some of OpenAI's refuse a temperature, and want another name for the longest answer.</param>
    public static string Question(string model, IReadOnlyList<AiChatMessage> messages, AiGenerationOptions options, IReadOnlyList<string>? tools, bool bare = false, bool think = false)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer, Plain))
        {
            json.WriteStartObject();
            json.WriteString("model", model);
            json.WriteBoolean("stream", true);
            json.WriteStartObject("stream_options");
            json.WriteBoolean("include_usage", true);
            json.WriteEndObject();
            json.WriteNumber(bare ? "max_completion_tokens" : "max_tokens", options.MaxOutputTokens);
            if (!bare)
            {
                json.WriteNumber("temperature", options.Temperature);
                json.WriteNumber("top_p", options.TopP);
                if (options.Stops is { Length: > 0 } stops)
                {
                    json.WriteStartArray("stop");
                    foreach (var text in stops) json.WriteStringValue(text);
                    json.WriteEndArray();
                }
            }
            if (think) json.WriteString("reasoning_effort", "medium");
            if (tools is { Count: > 0 })
            {
                json.WriteStartArray("tools");
                foreach (var tool in tools) json.WriteRawValue(tool);
                json.WriteEndArray();
            }
            json.WriteStartArray("messages");
            var calls = 0;
            string? open = null; // the call whose result has to come next
            foreach (var m in messages)
            {
                json.WriteStartObject();
                if (open is not null && m.Role == "user" && Between(m.Content, ResultBegins, ResultEnds) is { } result)
                {
                    json.WriteString("role", "tool");
                    json.WriteString("tool_call_id", open);
                    json.WriteString("content", result.Inside);
                    open = null;
                }
                else if (m.Role == "assistant" && Between(m.Content, CallBegins, CallEnds) is { } call && Read(call.Inside) is var (name, arguments))
                {
                    open = $"call_{++calls}";
                    json.WriteString("role", "assistant");
                    json.WriteString("content", call.Before.TrimEnd('\n'));
                    json.WriteStartArray("tool_calls");
                    json.WriteStartObject();
                    json.WriteString("id", open);
                    json.WriteString("type", "function");
                    json.WriteStartObject("function");
                    json.WriteString("name", name);
                    json.WriteString("arguments", arguments);
                    json.WriteEndObject();
                    json.WriteEndObject();
                    json.WriteEndArray();
                }
                else
                {
                    json.WriteString("role", m.Role);
                    if (m.Pictures is { Count: > 0 } pictures)
                    {
                        json.WriteStartArray("content");
                        foreach (var picture in pictures)
                        {
                            json.WriteStartObject();
                            json.WriteString("type", "image_url");
                            json.WriteStartObject("image_url");
                            json.WriteString("url", $"data:{KindOf(picture.File!)};base64,{Convert.ToBase64String(picture.File!)}");
                            json.WriteEndObject();
                            json.WriteEndObject();
                        }
                        json.WriteStartObject();
                        json.WriteString("type", "text");
                        json.WriteString("text", m.Content);
                        json.WriteEndObject();
                        json.WriteEndArray();
                    }
                    else json.WriteString("content", m.Content);
                }
                json.WriteEndObject();
            }
            json.WriteEndArray();
            json.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    /// <summary>What a tool said, out of a message of this app. Null when it is something else.</summary>
    internal static string? Result(string text) => Between(text, ResultBegins, ResultEnds)?.Inside;

    /// <summary>A tool's call in a message of this app, and the text before it.</summary>
    internal static (string Before, string Name, string Arguments)? Call(string text) =>
        Between(text, CallBegins, CallEnds) is { } call && Read(call.Inside) is var (name, arguments) ? (call.Before.TrimEnd('\n'), name, arguments) : null;

    static (string Before, string Inside)? Between(string text, string begins, string ends) =>
        text.EndsWith(ends, StringComparison.Ordinal) && text.IndexOf(begins, StringComparison.Ordinal) is >= 0 and var at && at + begins.Length <= text.Length - ends.Length
            ? (text[..at], text[(at + begins.Length)..^ends.Length]) : null;

    static (string Name, string Arguments)? Read(string call)
    {
        try
        {
            using var json = JsonDocument.Parse(call);
            return (json.RootElement.GetProperty("name").GetString()!, json.RootElement.GetProperty("arguments").GetRawText());
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException) { return null; } // then it stays text
    }

    internal static string KindOf(ReadOnlySpan<byte> file) => file switch
    {
        [0x89, (byte)'P', ..] => "image/png",
        [(byte)'G', (byte)'I', ..] => "image/gif",
        [(byte)'R', (byte)'I', (byte)'F', (byte)'F', ..] => "image/webp",
        _ => "image/jpeg",
    };

    /// <summary>What a provider says when it refuses, as short as it says it.</summary>
    public static string Refusal(int status, string body)
    {
        try
        {
            using var json = JsonDocument.Parse(body);
            if (json.RootElement is { ValueKind: JsonValueKind.Object } root && (root.TryGetProperty("error", out var error) || root.TryGetProperty("detail", out error)) && Words(error) is { } words)
                return status is 401 or 403 ? $"The provider doesn't accept the key, or needs one. It says: {words}" : words;
        }
        catch (JsonException) { }
        return status switch { 401 or 403 => "The provider doesn't accept the key, or needs one.", 404 => "The provider doesn't know this address or model.", 429 => "The provider takes no more questions for now.", _ => $"The provider answered with error {status}." };
    }

    internal static string? Words(JsonElement error) => error.ValueKind switch
    {
        JsonValueKind.String => error.GetString(),
        JsonValueKind.Object when error.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.String => message.GetString(),
        _ => null,
    } is { Length: > 0 } words ? words.Length > 500 ? words[..500] : words : null;

    /// <summary>Takes an answer apart, line by line as it comes (server-sent events). A tool's call comes in pieces, and is passed on when it is whole.</summary>
    public sealed class Answer(Action<string>? onThought, Action<string> onText, Action<AiChatUsage> onUsage, Action<AiToolCall>? onCall) : IAnswerReader
    {
        readonly Stopwatch _clock = Stopwatch.StartNew();
        readonly SortedDictionary<int, (string Name, StringBuilder Arguments)> _calls = [];
        (int Read, int Written)? _counted;
        double _first;
        bool _over;

        /// <summary>"stop", or "length" at the limit. Null before the end.</summary>
        public string? Reason { get; private set; }

        /// <summary>True when nothing comes any more.</summary>
        public bool Read(string line)
        {
            if (!line.StartsWith("data:", StringComparison.Ordinal)) return _over; // empty lines, comments that keep the connection alive, names of events
            var data = line.AsMemory(5).Trim();
            if (data.Span is "[DONE]")
            {
                End();
                return true;
            }
            using var frame = JsonDocument.Parse(data);
            var root = frame.RootElement;
            if (root.TryGetProperty("error", out var error) && error.ValueKind != JsonValueKind.Null) throw new HttpRequestException(Words(error) ?? "The provider broke off the answer.");
            if (root.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object) _counted = (Number(usage, "prompt_tokens"), Number(usage, "completion_tokens"));
            if (!root.TryGetProperty("choices", out var choices) || choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() == 0) return false;
            var choice = choices[0];
            if (choice.TryGetProperty("delta", out var delta) && delta.ValueKind == JsonValueKind.Object)
            {
                if ((Text(delta, "reasoning_content") ?? Text(delta, "reasoning")) is { } thought) { Began(); onThought?.Invoke(thought); }
                if (Text(delta, "content") is { } text) { Began(); onText(text); }
                if (delta.TryGetProperty("tool_calls", out var calls) && calls.ValueKind == JsonValueKind.Array) foreach (var call in calls.EnumerateArray()) { Began(); Gather(call); }
            }
            if (Text(choice, "finish_reason") is { } reason) Reason = reason == "length" ? "length" : "stop";
            return false;
        }

        /// <summary>The connection is at its end. Some servers leave out the last line.</summary>
        public void End()
        {
            if (_over) return;
            _over = true;
            if (Reason is null) return; // cut off
            foreach (var (name, arguments) in _calls.Values) onCall?.Invoke(new(name, arguments.Length == 0 ? "{}" : arguments.ToString()));
            var all = _clock.Elapsed.TotalMilliseconds;
            if (_counted is var (read, written)) onUsage(new(read, written, new(0, _first, Math.Max(0, all - _first), all)));
        }

        void Began() { if (_first == 0) _first = _clock.Elapsed.TotalMilliseconds; }

        void Gather(JsonElement call)
        {
            var at = call.TryGetProperty("index", out var index) && index.ValueKind == JsonValueKind.Number ? index.GetInt32() : _calls.Count;
            var (name, arguments) = _calls.GetValueOrDefault(at, ("", new()));
            if (call.TryGetProperty("function", out var function))
            {
                if (Text(function, "name") is { } more) name += more;
                if (Text(function, "arguments") is { } piece) arguments.Append(piece);
            }
            _calls[at] = (name, arguments);
        }
    }

    internal static string? Text(JsonElement json, string name) => json.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text ? text : null;
    internal static int Number(JsonElement json, string name) => json.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetInt32() : 0;
}
