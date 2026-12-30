using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using BrainSpawn.Brain;
using SpawnDev.AI;

namespace BrainSpawn.Server.Tests;

public class CharacterCardTests
{
    const string Newer = """
        { "spec": "chara_card_v3", "spec_version": "3.0", "data": { "name": "Mira", "description": "{{char}} keeps the lighthouse.", "personality": "calm", "scenario": "A storm.", "first_mes": "Come in, {{user}}!",
          "alternate_greetings": ["Who is there?", ""], "mes_example": "<START>\n{{user}}: Hi\n{{char}}: Hello", "system_prompt": "{{original}} Speak slowly.", "post_history_instructions": "Stay calm.", "creator_notes": "For rainy days", "creator": "Ann",
          "tags": ["sea", 7], "assets": [ { "type": "icon", "uri": "embeded://assets/icon/main.png", "name": "main", "ext": "png" } ],
          "character_book": { "scan_depth": 2, "entries": [
            { "keys": ["cat"], "content": "The cat is called Salt.", "enabled": true, "insertion_order": 5 },
            { "keys": ["storm"], "secondary_keys": ["night"], "selective": true, "content": "The lamp went out.", "enabled": true, "insertion_order": 2 },
            { "keys": [], "constant": true, "content": "It is 1911.", "enabled": true, "insertion_order": 9 },
            { "keys": ["boat"], "content": "Nobody has a boat.", "enabled": false, "insertion_order": 1 },
            { "keys": ["灯台"], "content": "It is white.", "enabled": true, "insertion_order": 1 } ] } } }
        """;

    static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);

    static byte[] Picture(params (string Name, string Json)[] texts)
    {
        using var to = new MemoryStream();
        to.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        foreach (var (name, json) in texts) Chunk("tEXt", [.. Encoding.Latin1.GetBytes(name), 0, .. Encoding.Latin1.GetBytes(Convert.ToBase64String(Bytes(json)))]);
        Chunk("IEND", []);
        return to.ToArray();

        void Chunk(string kind, byte[] data)
        {
            var length = new byte[4];
            BinaryPrimitives.WriteInt32BigEndian(length, data.Length);
            to.Write(length); to.Write(Encoding.ASCII.GetBytes(kind)); to.Write(data); to.Write(new byte[4]);
        }
    }

    static byte[] Zip(params (string Name, byte[] Data)[] files)
    {
        using var to = new MemoryStream();
        using (var zip = new ZipArchive(to, ZipArchiveMode.Create, true))
            foreach (var (name, data) in files) { using var entry = zip.CreateEntry(name).Open(); entry.Write(data); }
        return to.ToArray();
    }

    [Fact]
    public void All_of_a_character_is_read()
    {
        var (mira, picture) = CharacterCard.Read(Bytes(Newer));
        Assert.Null(picture);
        Assert.Equal(("Mira", "calm", "A storm.", "Speak slowly.", "Stay calm.", "For rainy days", "Ann", 2), (mira.Name, mira.Personality, mira.Scene, mira.Rules, mira.Reminder, mira.Notes, mira.Maker, mira.Depth));
        Assert.Equal(["Come in, {{user}}!", "Who is there?"], mira.Greetings);
        Assert.Equal(["sea"], mira.Tags);
        Assert.Equal("Come in, Sam!", mira.Filled(mira.Greetings[0], "Sam"));
        Assert.Equal("Mira keeps the lighthouse.", mira.Filled(mira.Description, "Sam"));
        Assert.Equal("$1 and Mira", mira.Filled("{{ USER }} and <BOT>", "$1")); // a name is not a pattern
    }

    [Fact]
    public void What_it_knows_comes_up_when_the_chat_comes_to_it()
    {
        var mira = CharacterCard.Read(Bytes(Newer)).Character;
        Assert.Equal(["It is 1911."], Known("Hello"));
        Assert.Equal(["The cat is called Salt.", "It is 1911."], Known("Whose Cat is that?"));
        Assert.Equal(["It is 1911."], Known("Please concatenate these.")); // no cat in it
        Assert.Equal(["It is 1911."], Known("What a storm!")); // the second word is missing
        Assert.Equal(["The lamp went out.", "It is 1911."], Known("What a storm!", "Yes, all night."));
        Assert.Equal(["It is 1911."], Known("Your cat", "Yes?", "Nothing.")); // too long ago
        Assert.Equal(["It is 1911."], Known("Is there a boat?")); // switched off
        Assert.Equal(["It is white.", "It is 1911."], Known("あの灯台は何ですか")); // no spaces between words
        IEnumerable<string> Known(params string[] messages) => mira.Known(messages).Select(l => l.Text);
    }

    [Fact]
    public void Pictures_and_packed_files_have_one_in_them()
    {
        var older = Newer.Replace("Mira", "Old Mira");
        var picture = Picture(("chara", older), ("Comment", "x"), ("ccv3", Newer));
        var read = CharacterCard.Read(picture);
        Assert.Equal(("Mira", picture), (read.Character.Name, read.Picture)); // the newer version counts
        Assert.Equal("Old Mira", CharacterCard.Read(Picture(("chara", older))).Character.Name);
        var packed = CharacterCard.Read(Zip(("card.json", Bytes(Newer)), ("assets/icon/main.png", [1, 2, 3])));
        Assert.Equal("Mira", packed.Character.Name);
        Assert.Equal([1, 2, 3], packed.Picture!);
        Assert.Null(CharacterCard.Read(Zip(("card.json", Bytes(Newer.Replace("embeded://assets/icon/main.png", "https://example.com/spy.png"))))).Picture); // nothing is fetched
    }

    [Fact]
    public void The_model_is_told_who_it_is_with_the_names_in_place()
    {
        var who = new Assistant(Guid.NewGuid().ToString("N"), "Mira", "", new("Use short sentences."), Plays: CharacterCard.Read(Bytes(Newer)).Character);
        var told = who.Told(new("Sam", "A sailor."));
        Assert.StartsWith("Speak slowly.\n\nYou are Mira, a character in a conversation with Sam.", told);
        foreach (var part in new[] { "Mira keeps the lighthouse.", "Personality: calm", "Scene: A storm.", "About Sam: A sailor.", "Sam: Hi\nMira: Hello", "Use short sentences." }) Assert.Contains(part, told);
        Assert.EndsWith("Stay calm.", told);
        Assert.DoesNotContain("{{", told);
        Assert.DoesNotContain("<START>", told);
        Assert.DoesNotContain("rainy", told); // that is for the user
        Assert.Contains("a conversation with User.", who.Told()); // nobody gave a name
        Assert.Equal("What Mira knows about this:\nThe cat is called Salt.\nIt is 1911.", who.Plays!.ToldOfLore(["Your cat?"], new()));
        Assert.StartsWith("Your name is Mira.\n\nUse", (who with { Plays = null }).Told(new("Sam"))); // an assistant is told nothing of it
    }

    [Fact]
    public void What_it_knows_stands_in_front_of_the_question_and_nothing_before_it_changes()
    {
        var photo = AiChatPicture.FromId("sha256:" + new string('a', 64));
        List<AiChatMessage> Chat() => [new("system", "You are Mira."), new("user", "Hello"), new("assistant", "Come in."), new("user", "Your cat?") { Pictures = [photo] }];
        var told = Character.WithLore(Chat(), "The cat is called Salt.");
        Assert.Equal(["You are Mira.", "Hello", "Come in.", "The cat is called Salt.\n\nYour cat?"], told.Select(m => m.Content));
        Assert.Equal(["system", "user", "assistant", "user"], told.Select(m => m.Role));
        Assert.Same(photo, Assert.Single(told[3].Pictures!));
        Assert.Equal("Your cat?", Character.WithLore(Chat(), "")[3].Content);
        Assert.Equal(["Come in."], Character.WithLore([new("assistant", "Come in.")], "The cat is called Salt.").Select(m => m.Content)); // nobody has asked anything
    }

    [Fact]
    public void It_is_kept_and_passed_on_as_it_is()
    {
        var mira = CharacterCard.Read(Bytes(Newer)).Character;
        Same(mira, CharacterCard.Read(CharacterCard.Write(mira)).Character);
        var kept = Assistant.Checked(new(Guid.NewGuid().ToString("N"), "Mira", "", new(), Plays: mira, Picture: "data:image/webp;base64,AAAA"));
        var json = System.Text.Json.JsonSerializer.Serialize(kept, BrainJson.Default.Assistant);
        var read = Assistant.Checked(System.Text.Json.JsonSerializer.Deserialize(json, BrainJson.Default.Assistant))!;
        Same(mira, read.Plays!);
        Assert.Equal("data:image/webp;base64,AAAA", read.Picture);
        foreach (var bad in new[] { "https://example.com/spy.png", "data:image/svg+xml;base64,AAAA", "data:image/png;base64,AA\" onerror=" }) Assert.Null(Assistant.Checked(read with { Picture = bad })!.Picture);
        var damaged = json.Replace("\"greetings\"", "\"x\"").Replace("\"lore\"", "\"y\"").Replace("\"scene\"", "\"z\"");
        Assert.NotEqual(json, damaged);
        Assert.Empty(Assistant.Checked(System.Text.Json.JsonSerializer.Deserialize(damaged, BrainJson.Default.Assistant))!.Plays!.Greetings);
        Assert.Null(Assistant.Checked(System.Text.Json.JsonSerializer.Deserialize("{\"id\":\"0123456789abcdef0123456789abcdef\",\"name\":\"Old\",\"about\":\"\",\"choices\":{}}", BrainJson.Default.Assistant))!.Plays); // from before there were characters

        static void Same(Character a, Character b) => Assert.Equal(System.Text.Json.JsonSerializer.Serialize(a), System.Text.Json.JsonSerializer.Serialize(b));
    }

    [Fact]
    public void It_is_written_into_its_picture()
    {
        var mira = CharacterCard.Read(Bytes(Newer)).Character with { Name = "Mira \u706f" };
        // A real picture of one pixel, with a character that was in it before.
        var pixel = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==");
        byte[] before = [.. pixel[..33], .. Picture(("ccv3", Newer.Replace("Mira", "Somebody")))[8..^12], .. pixel[33..]];
        Assert.Equal("Somebody", CharacterCard.Read(before).Character.Name);
        var written = CharacterCard.Write(mira, before);
        Assert.Equal(System.Text.Json.JsonSerializer.Serialize(mira), System.Text.Json.JsonSerializer.Serialize(CharacterCard.Read(written).Character));
        List<string> parts = [];
        for (var at = 8; at < written.Length;)
        {
            var length = BinaryPrimitives.ReadInt32BigEndian(written.AsSpan(at));
            var part = written.AsSpan(at + 4, length + 4);
            Assert.Equal(SumOf(part.ToArray()), BinaryPrimitives.ReadUInt32BigEndian(written.AsSpan(at + 8 + length)));
            var text = Encoding.Latin1.GetString(part);
            parts.Add(text.StartsWith("tEXt") ? text[..text.IndexOf('\0')] : text[..4]);
            if (text.StartsWith("tEXtchara")) Assert.Contains("\"chara_card_v2\"", Encoding.UTF8.GetString(Convert.FromBase64String(text[10..])));
            at += 12 + length;
        }
        Assert.Equal(["IHDR", "tEXtchara", "tEXtccv3", "IDAT", "IEND"], parts);
        Assert.Throws<FormatException>(() => CharacterCard.Write(mira, [1, 2, 3]));

        static uint SumOf(byte[] part) // a ZIP file has the same kind of sum
        {
            using var zip = new ZipArchive(new MemoryStream(Zip(("part", part))));
            return zip.Entries[0].Crc32;
        }
    }

    [Fact]
    public void The_first_version_has_everything_outside() =>
        Assert.Equal(("Bo", "Hi!"), CharacterCard.Read([0xEF, 0xBB, 0xBF, .. Bytes("""{ "name": "Bo", "description": "", "personality": "", "scenario": "", "first_mes": "Hi!", "mes_example": "" }""")]) is var bo ? (bo.Character.Name, bo.Character.Greetings[0]) : default);

    [Fact]
    public void What_is_no_character_is_refused_with_words_for_the_user()
    {
        byte[][] wrong = [[], Bytes("hello"), Bytes("[1]"), Bytes("""{ "name": "package", "version": "1.0" }"""), Bytes("""{ "data": { "name": 5, "description": "x" } }"""), Picture(), Picture(("chara", "{}")), Picture(("chara", Newer))[..60],
            Zip(("other.json", Bytes(Newer))), Zip(("card.json", new byte[CharacterCard.LongestJson + 1])), [.. "PK\x3\x4"u8, 1, 2, 3], new byte[CharacterCard.LongestFile + 1]];
        foreach (var file in wrong) Assert.EndsWith(".", Assert.Throws<FormatException>(() => CharacterCard.Read(file)).Message);
    }
}
