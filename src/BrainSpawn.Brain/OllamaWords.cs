using System.Text;
using System.Text.Json;
using SpawnDev.AI;

namespace BrainSpawn.Brain;

/// <summary>A chat in the words of Ollama's /api/chat, for engines that are not in this page: the desktop app's, and those of the other devices of the hive.</summary>
public static class OllamaWords
{
    /// <summary>Stages of the progress: an answer waits for a long chat.</summary>
    public const string SavingChat = "saving a chat", OpeningChat = "opening a chat";

    /// <param name="goOn">The last message is an answer that broke off, and the model is to go on with it.</param>
    /// <param name="keepAs">See <see cref="AiChatRequest.KeepAs"/>. Only the desktop app's engine takes it, from its own window.</param>
    public static string Question(string model, IReadOnlyList<AiChatMessage> messages, AiGenerationOptions options, bool think, IReadOnlyList<string>? tools, bool goOn = false, bool whole = false, string? keepAs = null)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteString("model", model);
            json.WriteBoolean("think", think);
            if (goOn) json.WriteBoolean("resume_final_message", true);
            if (whole) json.WriteBoolean("truncate", false);
            if (keepAs is not null) json.WriteString("keep_as", keepAs);
            json.WriteStartArray("messages");
            foreach (var m in messages)
            {
                json.WriteStartObject();
                json.WriteString("role", m.Role);
                json.WriteString("content", m.Content);
                if (m.Pictures is { Count: > 0 } pictures)
                {
                    json.WriteStartArray("images"); // the file, or the id of one that was sent before
                    foreach (var picture in pictures) { if (picture.File is { } file) json.WriteBase64StringValue(file); else json.WriteStringValue(picture.Id); }
                    json.WriteEndArray();
                }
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
            // A tool call ends with braces that it has already used. Made less likely, the last one was left out, and the call was shown as text (Qwen3 0.6B, 2 of 6 calls). What the user has chosen stays.
            json.WriteNumber("repeat_penalty", tools is { Count: > 0 } && options.RepetitionPenalty == Usual ? 1 : options.RepetitionPenalty);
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

    /// <summary>Asks for a model to be loaded, and for what its chats begin with to be read, before there is a question (POST /api/warm).</summary>
    public static string Warm(string model, string? system, IReadOnlyList<string>? tools, bool think)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteStartArray("kinds");
            json.WriteStringValue("chat");
            json.WriteEndArray();
            json.WriteString("model", model);
            json.WriteBoolean("think", think);
            if (system is not null) json.WriteString("system", system);
            if (tools is { Count: > 0 })
            {
                json.WriteStartArray("tools");
                foreach (var tool in tools) json.WriteRawValue(tool);
                json.WriteEndArray();
            }
            json.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    /// <summary>What went wrong with <see cref="Warm"/>, which is told in the answer. Null: nothing.</summary>
    public static string? WarmFailed(string answer)
    {
        using var json = JsonDocument.Parse(answer);
        return json.RootElement.TryGetProperty("failed", out var failed) && failed.ValueKind == JsonValueKind.Array && failed.GetArrayLength() > 0 ? failed[0].GetProperty("error").GetString() ?? "" : null;
    }

    static readonly float Usual = (float)new ChatChoices().Repetition;

    /// <summary>Takes an answer apart, line by line.</summary>
    /// <exception cref="ChatTooLongException">The question was to be read as a whole or not at all, and is too long for that.</exception>
    public sealed class Answer(Action<string>? onThought, Action<string> onText, Action<AiChatUsage> onUsage, Action<AiToolCall>? onCall)
    {
        /// <summary>"stop", or "length" at the limit. Null before the end.</summary>
        public string? Reason { get; private set; }

        /// <summary>True for the last line.</summary>
        public bool Read(string line)
        {
            if (line.Length == 0) return false;
            using var frame = JsonDocument.Parse(line);
            var root = frame.RootElement;
            if (root.TryGetProperty("error", out var error))
                throw root.TryGetProperty("code", out var code) && code.ValueKind == JsonValueKind.String && code.GetString() == SpawnDev.AI.Server.AiRequestException.TooLong
                    ? new ChatTooLongException(error.ToString(), (int)Number(root, "tokens")) : new HttpRequestException(error.ToString());
            if (root.TryGetProperty("message", out var message))
            {
                if (message.TryGetProperty("thinking", out var thinking) && thinking.GetString() is { Length: > 0 } thought) onThought?.Invoke(thought);
                if (message.GetProperty("content").GetString() is { Length: > 0 } text) onText(text);
                if (message.TryGetProperty("tool_calls", out var calls))
                    foreach (var call in calls.EnumerateArray()) onCall?.Invoke(new(call.GetProperty("function").GetProperty("name").GetString()!, call.GetProperty("function").GetProperty("arguments").GetRawText()));
            }
            if (!root.GetProperty("done").GetBoolean()) return false;
            // A call that nobody can read: cut off, or with a bracket too few. It stands at the end of the text as well. Turn takes it from there and lets the model try again.
            if (root.TryGetProperty("unread_tool_call", out var unread) && unread.GetString() is { Length: > 0 } broken) onCall?.Invoke(Tools.Broken(broken));
            onUsage(new AiChatUsage((int)Number(root, "prompt_eval_count"), (int)Number(root, "eval_count"),
                new AiChatTimings(Number(root, "load_duration") / 1e6, Number(root, "prompt_eval_duration") / 1e6, Number(root, "eval_duration") / 1e6, Number(root, "total_duration") / 1e6)));
            Reason = root.TryGetProperty("done_reason", out var reason) ? reason.GetString() ?? "stop" : "stop";
            return true;
        }

        static double Number(JsonElement root, string name) => root.TryGetProperty(name, out var value) ? value.GetDouble() : 0;
    }
}

/// <summary>A chat has more tokens than its model has room for.</summary>
/// <param name="tokens">How many it has, as the engine counts them.</param>
public sealed class ChatTooLongException(string message, int tokens) : HttpRequestException(message)
{
    public int Tokens => tokens;
}
