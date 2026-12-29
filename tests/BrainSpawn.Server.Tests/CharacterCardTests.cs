using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using BrainSpawn.Brain;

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
        Assert.Equal(("Mira", "calm", "A storm.", "Speak slowly.", "Stay calm.", "For rainy days", "Ann", 2), (mira.Name, mira.Personality, mira.Scene, mira.Told, mira.Reminder, mira.Notes, mira.Maker, mira.Depth));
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
