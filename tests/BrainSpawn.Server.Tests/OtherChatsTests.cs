using System.IO.Compression;
using System.Text;
using BrainSpawn.Brain;

namespace BrainSpawn.Server.Tests;

/// <summary>Chats from the exports of other apps. The files here are written as those apps write them, cut down to what is read.</summary>
public sealed class OtherChatsTests
{
    const string OfChatGpt = """
        [{"title":"Bread","create_time":1766000000.5,"update_time":1766000900.25,"conversation_id":"c-1","current_node":"a3","mapping":{
          "root":{"id":"root","message":null,"parent":null,"children":["s"]},
          "s":{"id":"s","message":{"author":{"role":"system"},"content":{"content_type":"text","parts":[""]},"metadata":{"is_visually_hidden_from_conversation":true}},"parent":"root","children":["u1","u2"]},
          "u1":{"id":"u1","message":{"author":{"role":"user"},"content":{"content_type":"text","parts":["How do I bake bred?"]},"metadata":{}},"parent":"s","children":["a1"]},
          "a1":{"id":"a1","message":{"author":{"role":"assistant"},"recipient":"all","content":{"content_type":"text","parts":["With flour."]},"metadata":{"model_slug":"gpt-5"}},"parent":"u1","children":[]},
          "u2":{"id":"u2","message":{"author":{"role":"user"},"content":{"content_type":"multimodal_text","parts":[{"content_type":"image_asset_pointer","asset_pointer":"x"},"How do I bake this bread?"]},"metadata":{}},"parent":"s","children":["t1","a4"]},
          "t1":{"id":"t1","message":{"author":{"role":"assistant"},"recipient":"web","content":{"content_type":"code","text":"search()"},"metadata":{}},"parent":"u2","children":["a2"]},
          "a2":{"id":"a2","message":{"author":{"role":"assistant"},"recipient":"all","content":{"content_type":"text","parts":["I looked it up."]},"metadata":{"model_slug":"gpt-5"}},"parent":"t1","children":["t2"]},
          "t2":{"id":"t2","message":{"author":{"role":"tool"},"content":{"content_type":"text","parts":["a page"]},"metadata":{}},"parent":"a2","children":["a3"]},
          "a3":{"id":"a3","message":{"author":{"role":"assistant"},"recipient":"all","content":{"content_type":"text","parts":["Slowly \uE200cite\uE202turn0search1\uE201and hot."]},"metadata":{}},"parent":"t2","children":[]},
          "a4":{"id":"a4","message":{"author":{"role":"assistant"},"recipient":"all","content":{"content_type":"text","parts":["Another answer."]},"metadata":{}},"parent":"u2","children":[]}}},
         {"title":"Empty","update_time":1766000000,"conversation_id":"c-2","current_node":"root","mapping":{"root":{"id":"root","message":null,"parent":null,"children":[]}}}]
        """;

    const string OfClaude = """
        [{"uuid":"k-1","name":"","updated_at":"2026-12-20T10:00:00.123456Z","chat_messages":[
          {"uuid":"m1","sender":"human","text":"Read this.","content":[{"type":"text","text":"Read this."}],"attachments":[{"file_name":"plan.txt","extracted_content":"..."}],"files":[{"file_name":"plan.txt"}]},
          {"uuid":"m2","sender":"assistant","text":"","content":[{"type":"thinking","thinking":"Hm."},{"type":"text","text":"Done."},{"type":"tool_use","name":"x"},{"type":"text","text":"It is good."}]}]}]
        """;

    const string OfOpenWebUi = """
        [{"id":"w-1","title":"Boats","updated_at":1766000000500,"chat":{"title":"Boats","history":{"currentId":"b","messages":{
          "a":{"id":"a","parentId":null,"role":"user","content":"Hello"},"b":{"id":"b","parentId":"a","role":"assistant","content":"<details type=\"reasoning\" done=\"true\">\n<summary>Thought</summary>\n> Hm.\n</details>\nAhoy","model":"qwen3:0.6b"},"c":{"id":"c","parentId":"a","role":"assistant","content":"Hi","model":"gemma"}}}}}]
        """;

    static Task<List<OtherChat>> ReadAsync(string text) => OtherChats.ReadAsync(new MemoryStream(Encoding.UTF8.GetBytes(text)));

    static MemoryStream Zip(params (string Name, string Text)[] files)
    {
        var file = new MemoryStream();
        using (var zip = new ZipArchive(file, ZipArchiveMode.Create, true))
            foreach (var (name, text) in files)
                using (var entry = new StreamWriter(zip.CreateEntry(name).Open())) entry.Write(text);
        file.Position = 0;
        return file;
    }

    [Fact]
    public async Task Of_ChatGPT_with_every_version()
    {
        var chat = Assert.Single(await ReadAsync(OfChatGpt)); // the empty one is none
        Assert.Equal(("ChatGPT", "Bread", new DateTime(2025, 12, 17, 19, 48, 20, 250, DateTimeKind.Utc)), (chat.From, chat.Title, chat.Updated));
        Assert.True(Assistant.IsId(chat.Id));
        Assert.Equal(
        [
            new("user", "How do I bake bred?", -1), new("assistant", "With flour.", 0, "gpt-5"),
            new("user", "*(a picture)*\n\nHow do I bake this bread?", -1), new("assistant", "I looked it up.\n\nSlowly and hot.", 2, "gpt-5"), new("assistant", "Another answer.", 2),
        ], chat.Messages);
        Assert.Equal(3, chat.Last); // the one that was shown
    }

    [Fact]
    public async Task Of_Claude()
    {
        var chat = Assert.Single(await ReadAsync(OfClaude));
        Assert.Equal(("Claude", "Read this.  *(plan.txt)*", 1), (chat.From, chat.Title, chat.Last)); // without a name the first question is one
        Assert.Equal([new("user", "Read this.\n\n*(plan.txt)*", -1), new("assistant", "Done.\n\nIt is good.", 0)], chat.Messages);
    }

    [Fact]
    public async Task Of_Open_WebUI()
    {
        var chat = Assert.Single(await ReadAsync(OfOpenWebUi));
        Assert.Equal([new("user", "Hello", -1), new("assistant", "Ahoy", 0, "qwen3:0.6b"), new("assistant", "Hi", 0, "gemma")], chat.Messages);
        Assert.Equal(("Open WebUI", "Boats", 1, new DateTime(2025, 12, 17, 19, 33, 20, 500, DateTimeKind.Utc)), (chat.From, chat.Title, chat.Last, chat.Updated));
    }

    [Fact]
    public async Task The_zip_file_is_read_as_it_comes_and_a_chat_keeps_its_id()
    {
        var chats = await OtherChats.ReadAsync(Zip(("user.json", "{}"), ("conversations-000.json", OfChatGpt), ("conversations-001.json", OfChatGpt.Replace("c-1", "c-9").Replace("1766000900.25", "1767000000"))));
        Assert.Equal(2, chats.Count);
        Assert.Equal((await ReadAsync(OfChatGpt))[0].Id, chats[1].Id); // the newest comes first
    }

    [Theory]
    [InlineData("Hello", "isn't an export")]
    [InlineData("{}", "isn't an export")]
    [InlineData("""[{"a":1}]""", "isn't an export")]
    [InlineData("""[{"uuid":"k","chat_messages":[{"uuid":"m","sender":"human","text":"Hi"}]},{"uuid":""", "damaged")]
    public async Task Anything_else_is_refused(string text, string why) => Assert.Contains(why, (await Assert.ThrowsAsync<IOException>(() => ReadAsync(text))).Message);

    [Fact]
    public async Task A_damaged_zip_and_one_of_something_else_are_refused()
    {
        Assert.Contains("isn't an export", (await Assert.ThrowsAsync<IOException>(() => OtherChats.ReadAsync(Zip(("photo.json", "[]"))))).Message);
        var whole = Zip(("conversations.json", OfChatGpt)).ToArray();
        Assert.Contains("damaged", (await Assert.ThrowsAsync<IOException>(() => OtherChats.ReadAsync(new MemoryStream(whole[..^40])))).Message);
    }

    [Fact]
    public async Task Messages_that_lead_in_circles_come_to_an_end()
    {
        var chat = Assert.Single(await ReadAsync("""[{"conversation_id":"c","mapping":{"u":{"message":{"author":{"role":"user"},"content":{"content_type":"text","parts":["Hi"]}},"parent":"gone"},"x":{"message":null,"parent":"y"},"y":{"message":null,"parent":"x"}}}]"""));
        Assert.Equal("Hi", Assert.Single(chat.Messages).Text);
    }
}
