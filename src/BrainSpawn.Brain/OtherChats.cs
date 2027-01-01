using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace BrainSpawn.Brain;

/// <param name="After">The place in the list of the message this one follows, -1 for a first message. A question that was edited and a second answer stand beside the first ones.</param>
/// <param name="Model">Who answered, as the other app calls it.</param>
public sealed record OtherMessage(string Role, string Text, int After, string? Model = null);

/// <summary>A chat that was had in another app.</summary>
/// <param name="Id">32 hexadecimal digits, always the same for the same chat: so it is found again when it is brought a second time.</param>
/// <param name="From">What the app is called.</param>
/// <param name="Last">The place of the last message that was shown.</param>
public sealed record OtherChat(string Id, string From, string Title, DateTime Updated, List<OtherMessage> Messages, int Last);

/// <summary>
/// Reads what other apps give their users as an export: ChatGPT and Claude (the zip file, or the conversations.json in it), and Open WebUI (a JSON file). One chat after the other, because such a file
/// can be hundreds of megabytes. Only texts are taken. See Plans/chats-of-other-apps.md.
/// </summary>
public static partial class OtherChats
{
    public const string ChatGpt = "ChatGPT", Claude = "Claude", OpenWebUi = "Open WebUI";
    const string NotKnown = "This isn't an export that BrainSpawn can read. It reads those of ChatGPT, Claude and Open WebUI.", Damaged = "This file is damaged or incomplete.";
    const int LongestTitle = 200;

    /// <summary>Marks for sources and the like, which only ChatGPT's own page can draw.</summary>
    [GeneratedRegex("\uE200.*?\uE201|[\uE200-\uE206]|\u3010\\d+\u2020[^\u3011]*\u3011", RegexOptions.Singleline)] private static partial Regex Marks();

    /// <summary>Open WebUI writes what a model thought, and which tools it used, into the answer.</summary>
    [GeneratedRegex("<details[^>]*\\btype=\"(reasoning|tool_calls|code_interpreter)\"[^>]*>.*?</details>", RegexOptions.Singleline)] private static partial Regex Aside();

    /// <param name="file">It must be possible to go back in it.</param>
    /// <param name="pause">Called after each chat, so that a page can draw.</param>
    /// <exception cref="IOException">With a sentence for the user.</exception>
    public static async Task<List<OtherChat>> ReadAsync(Stream file, Func<ValueTask>? pause = null)
    {
        var chats = new Dictionary<string, OtherChat>();
        try
        {
            var start = new byte[2];
            var zipped = await file.ReadAtLeastAsync(start, 2, throwOnEndOfStream: false) == 2 && start is [(byte)'P', (byte)'K'];
            file.Position = 0;
            if (!zipped) await TakeAsync(file);
            else
            {
                using var zip = new ZipArchive(file, ZipArchiveMode.Read, leaveOpen: true);
                // ChatGPT puts many chats into several files: conversations-000.json, conversations-001.json.
                var lists = zip.Entries.Where(e => e.Name.StartsWith("conversations", StringComparison.OrdinalIgnoreCase) && e.Name.EndsWith(".json", StringComparison.OrdinalIgnoreCase)).ToList();
                if (lists.Count == 0) throw new IOException(NotKnown);
                foreach (var list in lists)
                {
                    await using var text = list.Open();
                    await TakeAsync(text);
                }
            }
        }
        catch (JsonException ex) { throw new IOException(chats.Count > 0 ? Damaged : NotKnown, ex); }
        catch (InvalidDataException ex) { throw new IOException(Damaged, ex); }
        return [.. chats.Values.OrderByDescending(c => c.Updated)];

        async Task TakeAsync(Stream text)
        {
            var (seen, known) = (0, 0);
            await foreach (var one in JsonSerializer.DeserializeAsyncEnumerable(text, BrainJson.Default.JsonElement))
            {
                seen++;
                if (one.ValueKind == JsonValueKind.Object && Read(one, out var chat))
                {
                    known++;
                    if (chat is not null) chats[chat.Id] = chat;
                }
                if (pause is not null) await pause();
            }
            if (seen > 0 && known == 0) throw new IOException(NotKnown);
        }
    }

    /// <returns>Whether it is a chat of an app that is known. An empty one is known, too, and gives none.</returns>
    static bool Read(JsonElement one, out OtherChat? chat)
    {
        chat = null;
        if (one.TryGetProperty("mapping", out var mapping) && mapping.ValueKind == JsonValueKind.Object) chat = OfChatGpt(one, mapping);
        else if (one.TryGetProperty("chat_messages", out var said) && said.ValueKind == JsonValueKind.Array) chat = OfClaude(one, said);
        else if (one.TryGetProperty("chat", out var inner) && inner.ValueKind == JsonValueKind.Object) chat = OfOpenWebUi(one, inner);
        else return false;
        return true;
    }

    /// <summary>A message as it is in the file. Those without a text lead on to what follows them.</summary>
    sealed record Node(string Id, string? Parent, string? Role, string Text, string? Model = null);

    static OtherChat? OfChatGpt(JsonElement one, JsonElement mapping)
    {
        var nodes = new List<Node>();
        foreach (var entry in mapping.EnumerateObject())
        {
            if (entry.Value.ValueKind != JsonValueKind.Object) continue;
            var (role, text, model) = ((string?)null, "", (string?)null);
            if (entry.Value.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.Object)
            {
                role = message.TryGetProperty("author", out var author) ? Word(author, "role") : null;
                var hidden = message.TryGetProperty("metadata", out var about) && about.ValueKind == JsonValueKind.Object && about.TryGetProperty("is_visually_hidden_from_conversation", out var h) && h.ValueKind == JsonValueKind.True;
                // What a model writes to a tool is not meant for the user.
                if (!hidden && Word(message, "recipient") is null or "all" && message.TryGetProperty("content", out var content) && Word(content, "content_type") is "text" or "multimodal_text") text = Parts(content);
                model = about.ValueKind == JsonValueKind.Object ? Word(about, "model_slug") : null;
            }
            nodes.Add(new(entry.Name, Word(entry.Value, "parent"), role, Marks().Replace(text, "").Trim(), model));
        }
        return Of(ChatGpt, Word(one, "conversation_id") ?? Word(one, "id"), Word(one, "title"), Time(one, "update_time") ?? Time(one, "create_time"), nodes, Word(one, "current_node"));

        static string Parts(JsonElement content)
        {
            if (!content.TryGetProperty("parts", out var parts) || parts.ValueKind != JsonValueKind.Array) return "";
            return string.Join("\n\n", parts.EnumerateArray().Select(p => p.ValueKind == JsonValueKind.String ? p.GetString()! : Word(p, "content_type") switch
            {
                "image_asset_pointer" => "*(a picture)*",
                "audio_transcription" => Word(p, "text") ?? "",
                _ => "",
            }).Where(p => p.Length > 0));
        }
    }

    static OtherChat? OfClaude(JsonElement one, JsonElement said)
    {
        var nodes = new List<Node>();
        foreach (var message in said.EnumerateArray())
        {
            if (message.ValueKind != JsonValueKind.Object) continue;
            var text = message.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array
                ? string.Join("\n\n", content.EnumerateArray().Where(c => Word(c, "type") == "text").Select(c => Word(c, "text")?.Trim()).Where(t => t is { Length: > 0 })) : "";
            if (text.Length == 0) text = Word(message, "text")?.Trim() ?? "";
            var files = new[] { "attachments", "files" }.SelectMany(k => message.TryGetProperty(k, out var all) && all.ValueKind == JsonValueKind.Array ? all.EnumerateArray().Select(f => Word(f, "file_name")) : []).Where(f => f is { Length: > 0 }).Distinct().ToList();
            if (files.Count > 0) text = $"{text}\n\n*({string.Join(", ", files)})*".Trim();
            var id = Word(message, "uuid") ?? $"#{nodes.Count}";
            // Older exports do not say what a message follows. Then it is the one before it.
            var parent = Word(message, "parent_message_uuid") ?? (nodes.Count > 0 ? nodes[^1].Id : null);
            nodes.Add(new(id, parent, Word(message, "sender") == "human" ? "user" : "assistant", text));
        }
        return Of(Claude, Word(one, "uuid"), Word(one, "name"), Time(one, "updated_at") ?? Time(one, "created_at"), nodes, Word(one, "current_leaf_message_uuid") ?? nodes.LastOrDefault()?.Id);
    }

    static OtherChat? OfOpenWebUi(JsonElement one, JsonElement chat)
    {
        var nodes = new List<Node>();
        string? last = null;
        if (chat.TryGetProperty("history", out var history) && history.ValueKind == JsonValueKind.Object && history.TryGetProperty("messages", out var all) && all.ValueKind == JsonValueKind.Object)
        {
            last = Word(history, "currentId");
            foreach (var entry in all.EnumerateObject())
                if (entry.Value.ValueKind == JsonValueKind.Object) nodes.Add(new(entry.Name, Word(entry.Value, "parentId"), Word(entry.Value, "role"), Aside().Replace(Word(entry.Value, "content") ?? "", "").Trim(), Word(entry.Value, "model")));
        }
        return Of(OpenWebUi, Word(one, "id") ?? Word(chat, "id"), Word(one, "title") ?? Word(chat, "title"), Time(one, "updated_at") ?? Time(one, "created_at"), nodes, last);
    }

    static OtherChat? Of(string from, string? id, string? title, DateTime? updated, List<Node> nodes, string? last)
    {
        var (known, messages, places) = (nodes.Select(n => n.Id).ToHashSet(), new List<OtherMessage>(), new Dictionary<string, int>());
        var following = nodes.ToLookup(n => n.Parent is { } p && p != n.Id && known.Contains(p) ? p : "");
        var open = new Stack<(Node Node, int After)>(following[""].Reverse().Select(n => (n, -1)));
        var done = new HashSet<string>(); // a damaged file may lead in circles
        while (open.TryPop(out var next))
        {
            var (node, after) = next;
            if (!done.Add(node.Id)) continue;
            if (node.Role is "user" or "assistant" && node.Text.Length > 0)
            {
                // After a tool, a model goes on in a message of its own. For the reader that is one answer.
                if (node.Role == "assistant" && after >= 0 && after == messages.Count - 1 && messages[after].Role == "assistant" && following[node.Parent ?? ""].Count() == 1)
                    messages[after] = messages[after] with { Text = messages[after].Text + "\n\n" + node.Text };
                else
                {
                    messages.Add(new(node.Role, node.Text, after, node.Model));
                    after = messages.Count - 1;
                }
            }
            places[node.Id] = after;
            foreach (var child in following[node.Id].Reverse()) open.Push((child, after));
        }
        if (!messages.Exists(m => m.Role == "user")) return null;
        title = title?.ReplaceLineEndings(" ").Trim() is { Length: > 0 } own ? own : messages.Find(m => m.Role == "user")!.Text.ReplaceLineEndings(" ");
        if (title.Length > LongestTitle) title = title[..LongestTitle].TrimEnd() + "...";
        var key = $"{from}:{id ?? $"{title}{updated:O}"}";
        return new(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..32], from, title, updated ?? DateTime.UnixEpoch, messages, last is not null && places.TryGetValue(last, out var shown) && shown >= 0 ? shown : messages.Count - 1);
    }

    static string? Word(JsonElement of, string name) => of.ValueKind == JsonValueKind.Object && of.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>Seconds or milliseconds since 1970 in some, a date in others.</summary>
    static DateTime? Time(JsonElement of, string name)
    {
        if (!of.TryGetProperty(name, out var value)) return null;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var since) && since is > 0 and < 100_000_000_000_000) return DateTime.UnixEpoch.AddSeconds(since < 100_000_000_000 ? since : since / 1000);
        return value.ValueKind == JsonValueKind.String && value.TryGetDateTimeOffset(out var at) ? at.UtcDateTime : null;
    }
}
