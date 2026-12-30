using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using SpawnDev.AI;

namespace BrainSpawn.Brain;

/// <summary>Something a character knows that is only told to the model when the chat comes to it.</summary>
/// <param name="Keys">One of these words in the last messages brings it up.</param>
/// <param name="Also">Then one of these has to be there as well. Empty: nothing else has to.</param>
/// <param name="Always">Told in every chat, whatever is said.</param>
/// <param name="Order">Those with a lower number come first.</param>
public sealed record Lore(IReadOnlyList<string> Keys, string Text, IReadOnlyList<string> Also, bool Always = false, bool CaseMatters = false, bool On = true, int Order = 0);

/// <summary>Who a character is. Texts may have {{char}} and {{user}} in them, which stand for the two names.</summary>
/// <param name="Greetings">How a chat with it can begin. The first is the usual one.</param>
/// <param name="Examples">Pieces of talk that show how it speaks.</param>
/// <param name="Rules">Instructions of whoever made it, before everything else.</param>
/// <param name="Reminder">What it should keep in mind above all.</param>
/// <param name="Notes">Of whoever made it, for the user. The model is not told of them.</param>
/// <param name="Depth">In so many of the last messages the words of <see cref="Lore"/> are looked for.</param>
public sealed record Character(string Name, string Description, string Personality, string Scene, IReadOnlyList<string> Greetings, string Examples, string Rules, string Reminder, string Notes, string Maker, IReadOnlyList<string> Tags,
    IReadOnlyList<Lore> Lore, int Depth = 4)
{
    /// <summary>What another version or a curious user may have stored, brought back to what the app takes.</summary>
    /// <param name="name">Of its assistant. It has no other.</param>
    public Character Checked(string name) => this with
    {
        Name = name, Description = Description ?? "", Personality = Personality ?? "", Scene = Scene ?? "", Examples = Examples ?? "", Rules = Rules ?? "", Reminder = Reminder ?? "", Notes = Notes ?? "", Maker = Maker ?? "",
        Greetings = [.. (Greetings ?? []).Where(g => !string.IsNullOrWhiteSpace(g)).Take(CharacterCard.MostGreetings)], Tags = Tags ?? [], Depth = Math.Clamp(Depth, 1, 100),
        Lore = [.. (Lore ?? []).Where(l => l is { Text.Length: > 0 }).Select(l => l with { Keys = [.. (l.Keys ?? []).Where(k => !string.IsNullOrWhiteSpace(k))], Also = [.. (l.Also ?? []).Where(k => !string.IsNullOrWhiteSpace(k))] }).Take(CharacterCard.MostLore)],
    };

    /// <summary>What the model is told before every chat with it.</summary>
    /// <param name="more">Instructions of the user.</param>
    public string Told(Me me, string more)
    {
        var user = me.Called;
        List<string> parts = [Filled(Rules, user), $"You are {Name}, a character in a conversation with {user}. Answer as {Name} would. Write only what {Name} says and does, and never speak or act for {user}.",
            Filled(Description, user), Titled("Personality", Personality), Titled("Scene", Scene), me.About.Trim() is { Length: > 0 } about ? $"About {user}: {about}" : "",
            Examples.Trim().Length > 0 ? $"This is how {Name} talks. These are only examples and not part of the conversation:\n{Filled(Regex.Replace(Examples, @"^\s*<START>\s*$", "", RegexOptions.Multiline | RegexOptions.IgnoreCase), user).Trim()}" : "",
            more.Trim(), Filled(Reminder, user)];
        return string.Join("\n\n", parts.Select(p => p.Trim()).Where(p => p.Length > 0));

        string Titled(string title, string text) => text.Trim().Length > 0 ? $"{title}: {Filled(text, user)}" : "";
    }

    /// <summary>In characters: more of what it knows is left out, so that the chat itself has room.</summary>
    public const int MostKnown = 6000;

    /// <summary>What it is told of <see cref="Lore"/> for these messages, the newest last. Empty: nothing of it belongs to them.</summary>
    public string ToldOfLore(IReadOnlyList<string> messages, Me me)
    {
        var (told, room) = (new List<string>(), MostKnown);
        foreach (var one in Known(messages))
            if (Filled(one.Text, me.Called) is var text && text.Length <= room) { told.Add(text); room -= text.Length; }
        return told.Count == 0 ? "" : $"What {Name} knows about this:\n{string.Join('\n', told)}";
    }

    /// <summary>
    /// Puts what it knows about a question in front of that question. It is another text each time: at the beginning of the chat, all that stands behind it would have to be read again.
    /// </summary>
    public static List<AiChatMessage> WithLore(List<AiChatMessage> messages, string lore)
    {
        if (lore.Length > 0 && messages.FindLastIndex(m => m.Role == "user") is >= 0 and var at)
            messages[at] = new("user", $"{lore}\n\n{messages[at].Content}") { Pictures = messages[at].Pictures };
        return messages;
    }

    /// <summary>A text of it with the names in place.</summary>
    public string Filled(string text, string user) => Regex.Replace(text, @"\{\{\s*(char|user)\s*\}\}|<(BOT|USER)>", m => (m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value).ToLowerInvariant() is "user" ? user : Name, RegexOptions.IgnoreCase);

    /// <summary>What it knows that belongs to these messages, the newest last.</summary>
    public IEnumerable<Lore> Known(IReadOnlyList<string> messages)
    {
        var said = string.Join('\n', messages.Skip(Math.Max(0, messages.Count - Depth)));
        return Lore.Where(l => l.On && (l.Always || l.Keys.Any(k => Has(k, l)) && (l.Also.Count == 0 || l.Also.Any(k => Has(k, l))))).OrderBy(l => l.Order);

        bool Has(string word, Lore of)
        {
            var how = of.CaseMatters ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            for (var at = said.IndexOf(word, how); at >= 0; at = said.IndexOf(word, at + 1, how))
                if (!Goes(at - 1, word[0]) && !Goes(at + word.Length, word[^1])) return true; // "cat" is not in "concatenate"
            return false;
        }

        // Whether the word goes on at this place. Languages without spaces between words have no such places.
        bool Goes(int at, char edge) => at >= 0 && at < said.Length && Spaced(edge) && Spaced(said[at]);
        static bool Spaced(char c) => char.IsLetterOrDigit(c) && c is < '\u0E00' or (> '\u10FF' and < '\u1780');
    }
}

/// <summary>Who the user is for the characters.</summary>
public sealed record Me(string Name = "", string About = "")
{
    public const int LongestAbout = 2000;
    [System.Text.Json.Serialization.JsonIgnore] public string Called => Name.Trim() is { Length: > 0 } name ? name : "User";
    public Me Checked() => new((Name ?? "").Trim() is var n && n.Length > Assistant.LongestName ? n[..Assistant.LongestName] : n, (About ?? "") is var a && a.Length > LongestAbout ? a[..LongestAbout] : a);
}

/// <summary>What was in the file of a character.</summary>
/// <param name="Picture">Its picture, as it was in the file. Null: there is none.</param>
public sealed record CharacterFile(Character Character, byte[]? Picture);

/// <summary>
/// Reads the files in which people pass characters on: a PNG picture with the character in its text, JSON, or CHARX, which is a ZIP file. The three versions of the format are public: https://github.com/kwaroran/character-card-spec-v3.
/// Such files come from strangers, so everything has a limit, and nothing in them is run.
/// </summary>
public static class CharacterCard
{
    public const int LongestFile = 50 << 20, LongestJson = 8 << 20, LongestText = 60_000, MostLore = 2000, MostGreetings = 50;

    /// <exception cref="FormatException">It is no character. The message is for the user.</exception>
    public static CharacterFile Read(byte[] file)
    {
        if (file.Length > LongestFile) throw new FormatException($"This file is too large. A character can have up to {LongestFile >> 20} MB.");
        if (file.AsSpan().StartsWith(Png)) return new(FromJson(InPicture(file) ?? throw new FormatException("There is no character in this picture. Some websites remove it: try to download the original file.")), file);
        if (file.AsSpan().StartsWith("PK\x3\x4"u8)) return FromZip(file);
        return new(FromJson(file), null);
    }

    /// <summary>The character as others read it, in the newest version of the format.</summary>
    public static byte[] Write(Character of) => Write(of, false);

    static byte[] Write(Character of, bool older)
    {
        using var to = new MemoryStream();
        using (var json = new Utf8JsonWriter(to, new() { Indented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            json.WriteStartObject();
            json.WriteString("spec", older ? "chara_card_v2" : "chara_card_v3");
            json.WriteString("spec_version", older ? "2.0" : "3.0");
            json.WriteStartObject("data");
            foreach (var (name, text) in new[] { ("name", of.Name), ("description", of.Description), ("personality", of.Personality), ("scenario", of.Scene), ("first_mes", of.Greetings.FirstOrDefault() ?? ""), ("mes_example", of.Examples), ("system_prompt", of.Rules),
                ("post_history_instructions", of.Reminder), ("creator_notes", of.Notes), ("creator", of.Maker), ("character_version", "") }) json.WriteString(name, text);
            Texts("alternate_greetings", of.Greetings.Skip(1));
            Texts("group_only_greetings", []);
            Texts("tags", of.Tags);
            json.WriteStartObject("extensions");
            json.WriteEndObject();
            if (of.Lore.Count > 0)
            {
                json.WriteStartObject("character_book");
                json.WriteNumber("scan_depth", of.Depth);
                json.WriteStartObject("extensions");
                json.WriteEndObject();
                json.WriteStartArray("entries");
                foreach (var one in of.Lore)
                {
                    json.WriteStartObject();
                    Texts("keys", one.Keys);
                    Texts("secondary_keys", one.Also);
                    json.WriteString("content", one.Text);
                    foreach (var (name, value) in new[] { ("selective", one.Also.Count > 0), ("constant", one.Always), ("case_sensitive", one.CaseMatters), ("enabled", one.On), ("use_regex", false) }) json.WriteBoolean(name, value);
                    json.WriteNumber("insertion_order", one.Order);
                    json.WriteStartObject("extensions");
                    json.WriteEndObject();
                    json.WriteEndObject();
                }
                json.WriteEndArray();
                json.WriteEndObject();
            }
            json.WriteEndObject();
            json.WriteEndObject();

            void Texts(string name, IEnumerable<string> all)
            {
                json.WriteStartArray(name);
                foreach (var one in all) json.WriteStringValue(one);
                json.WriteEndArray();
            }
        }
        return to.ToArray();
    }

    /// <summary>Its picture with the character in the text of the file, as characters are passed on. Programs that know only the older version of the format find that, too.</summary>
    /// <exception cref="FormatException">The picture is no PNG file.</exception>
    public static byte[] Write(Character of, byte[] png)
    {
        if (!png.AsSpan().StartsWith(Png)) throw new FormatException("This picture is not a PNG file.");
        using var to = new MemoryStream();
        to.Write(Png);
        for (var rest = png.AsSpan(Png.Length); rest.Length >= 12;)
        {
            var whole = (int)Math.Min((uint)rest.Length, BinaryPrimitives.ReadUInt32BigEndian(rest) + 12L);
            var kind = rest.Slice(4, 4);
            if (!kind.SequenceEqual("tEXt"u8)) to.Write(rest[..whole]); // what it said before is somebody else's
            if (kind.SequenceEqual("IHDR"u8)) { Add("chara", Write(of, true)); Add("ccv3", Write(of, false)); } // this part has to stay the first
            rest = rest[whole..];
        }
        return to.ToArray();

        void Add(string name, byte[] json)
        {
            byte[] part = [.. "tEXt"u8, .. Encoding.Latin1.GetBytes(name), 0, .. Encoding.Latin1.GetBytes(Convert.ToBase64String(json))];
            Number((uint)part.Length - 4);
            to.Write(part);
            var sum = uint.MaxValue; // CRC-32
            foreach (var one in part)
            {
                sum ^= one;
                for (var i = 0; i < 8; i++) sum = (sum & 1) != 0 ? sum >> 1 ^ 0xEDB88320 : sum >> 1;
            }
            Number(~sum);
        }

        void Number(uint n)
        {
            Span<byte> four = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(four, n);
            to.Write(four);
        }
    }

    static ReadOnlySpan<byte> Png => [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary>The JSON in the text of a PNG picture. A newer version, in "ccv3", counts more than the older one in "chara".</summary>
    static byte[]? InPicture(ReadOnlySpan<byte> file)
    {
        byte[]? old = null;
        for (var rest = file[Png.Length..]; rest.Length >= 12;)
        {
            var length = BinaryPrimitives.ReadUInt32BigEndian(rest);
            if (length > (uint)(rest.Length - 12)) break; // cut off
            ReadOnlySpan<byte> kind = rest.Slice(4, 4), data = rest.Slice(8, (int)length);
            if (kind.SequenceEqual("tEXt"u8) && data.IndexOf((byte)0) is > 0 and var end)
            {
                var name = Encoding.Latin1.GetString(data[..end]);
                if (name is "ccv3" && Decoded(data[(end + 1)..]) is { } found) return found;
                if (name is "chara") old ??= Decoded(data[(end + 1)..]);
            }
            if (kind.SequenceEqual("IEND"u8)) break;
            rest = rest[(12 + (int)length)..];
        }
        return old;

        static byte[]? Decoded(ReadOnlySpan<byte> text)
        {
            try { return Convert.FromBase64String(Encoding.Latin1.GetString(text)); }
            catch (FormatException) { return null; }
        }
    }

    static CharacterFile FromZip(byte[] file)
    {
        try
        {
            using var zip = new ZipArchive(new MemoryStream(file, false));
            var character = FromJson(Unpacked(zip.GetEntry("card.json"), LongestJson) ?? throw new FormatException("There is no character in this file."), out var icon);
            // Only pictures that are in the file. An address on the internet would tell somebody that it was opened.
            var name = icon is not null && icon.StartsWith("embeded://", StringComparison.OrdinalIgnoreCase) ? icon["embeded://".Length..] : null; // the format spells it so
            return new(character, name is null ? null : Unpacked(zip.GetEntry(name), LongestFile));
        }
        catch (InvalidDataException) { throw new FormatException("This file is damaged."); }

        // The size in the list of a ZIP file can be wrong, so what comes out is counted.
        static byte[]? Unpacked(ZipArchiveEntry? entry, int longest)
        {
            if (entry is null) return null;
            using var from = entry.Open();
            using var to = new MemoryStream();
            var part = new byte[81920];
            for (int read; (read = from.Read(part)) > 0; to.Write(part, 0, read))
                if (to.Length + read > longest) throw new FormatException("This file is too large.");
            return to.ToArray();
        }
    }

    static Character FromJson(byte[] json) => FromJson(json, out _);

    static Character FromJson(byte[] json, out string? icon)
    {
        icon = null;
        if (json.Length > LongestJson) throw new FormatException("This file is too large.");
        try
        {
            using var read = JsonDocument.Parse(json.AsMemory(json.AsSpan().StartsWith("\uFEFF"u8) ? 3 : 0), new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            var card = read.RootElement;
            if (card.ValueKind == JsonValueKind.Object && card.TryGetProperty("data", out var inner) && inner.ValueKind == JsonValueKind.Object) card = inner; // the first version has everything outside
            var name = Text(card, "name", Assistant.LongestName);
            if (name.Length == 0 || !card.TryGetProperty("description", out _) && !card.TryGetProperty("first_mes", out _)) throw new FormatException("There is no character in this file.");
            icon = Items(card, "assets").Where(a => Text(a, "type") == "icon").OrderBy(a => Text(a, "name") == "main" ? 0 : 1).Select(a => Text(a, "uri")).FirstOrDefault();
            var book = card.TryGetProperty("character_book", out var b) && b.ValueKind == JsonValueKind.Object ? b : default;
            string[] greetings = [Text(card, "first_mes"), .. Texts(card, "alternate_greetings")];
            return new(name, Text(card, "description"), Text(card, "personality"), Text(card, "scenario"), [.. greetings.Where(g => g.Length > 0).Take(MostGreetings)], Text(card, "mes_example"), Original(Text(card, "system_prompt")),
                Original(Text(card, "post_history_instructions")), Text(card, "creator_notes"), Text(card, "creator", 200), [.. Texts(card, "tags").Take(50)],
                [.. Items(book, "entries").Take(MostLore).Select(Known).Where(l => l.Text.Length > 0 && (l.Always || l.Keys.Count > 0))], Math.Clamp(Number(book, "scan_depth", 4), 1, 100));
        }
        catch (JsonException) { throw new FormatException("There is no character in this file."); }

        static Lore Known(JsonElement e) => new(Texts(e, "keys"), Text(e, "content"), Is(e, "selective") ? Texts(e, "secondary_keys") : [], Is(e, "constant"), Is(e, "case_sensitive"), !e.TryGetProperty("enabled", out var on) || on.ValueKind != JsonValueKind.False, Number(e, "insertion_order", 0));

        // Stands for the instructions of the app. Ours are told anyway.
        static string Original(string text) => text.Replace("{{original}}", "", StringComparison.OrdinalIgnoreCase).Trim();
    }

    static string Text(JsonElement of, string name, int longest = LongestText) => of.ValueKind == JsonValueKind.Object && of.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? Cut(value.GetString()!, longest) : "";
    static string Cut(string text, int longest) => text.ReplaceLineEndings("\n").Trim() is var trimmed && trimmed.Length > longest ? trimmed[..longest] : trimmed;
    static IEnumerable<JsonElement> Items(JsonElement of, string name) => of.ValueKind == JsonValueKind.Object && of.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array ? value.EnumerateArray() : [];
    static List<string> Texts(JsonElement of, string name) => [.. Items(of, name).Where(v => v.ValueKind == JsonValueKind.String).Select(v => Cut(v.GetString()!, LongestText)).Where(v => v.Length > 0)];
    static bool Is(JsonElement of, string name) => of.ValueKind == JsonValueKind.Object && of.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
    static int Number(JsonElement of, string name, int otherwise) => of.ValueKind == JsonValueKind.Object && of.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) ? number : otherwise;
}
