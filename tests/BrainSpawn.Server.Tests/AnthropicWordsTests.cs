using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using BrainSpawn.Brain;
using SpawnDev.AI;
using Xunit.Abstractions;

namespace BrainSpawn.Server.Tests;

/// <summary>A provider that is asked in the words of Anthropic's API. BrainSpawn's own address for other programs understands them too, so it is the provider here (Plans/outside-providers.md).</summary>
public sealed class AnthropicWordsTests(ITestOutputHelper output)
{
    const string Toy = "tinystories:260k";
    static readonly string? Device = Environment.GetEnvironmentVariable("BRAINSPAWN_DEVICE") is { Length: > 0 } name ? name : null;

    static JsonElement Asked(IReadOnlyList<AiChatMessage> chat, AiGenerationOptions? options = null, IReadOnlyList<string>? tools = null, bool think = false) =>
        JsonDocument.Parse(AnthropicWords.Question("m", chat, options ?? new() { MaxOutputTokens = 100 }, tools, think: think)).RootElement;

    [Fact]
    public async Task A_provider_answers_piece_by_piece_and_says_what_it_read_and_wrote()
    {
        await using var rig = await ServerRig.StartAsync(Device);
        await using var api = await ApiTests.StartAsync(rig, ApiTests.FreePort());
        using (var direct = new HttpClient { BaseAddress = new Uri(api.State.Address!) }) Assert.Equal(HttpStatusCode.OK, (await direct.PostAsJsonAsync("/api/pull", new { model = Toy, stream = false })).StatusCode);
        var providers = new Providers(new ProviderFiles(Path.Combine(rig.DataPath, "providers"), output.WriteLine), new HttpClient { Timeout = Timeout.InfiniteTimeSpan });
        var provider = new Provider("home", "Home", api.State.Address + "/v1/messages");
        Assert.Contains(await providers.ModelsAsync(provider), m => m.Name == Toy);
        await providers.SaveAsync(provider with { Models = [new(Toy)] });
        Assert.True(Assert.Single(await providers.ProvidersAsync()).Anthropic);

        var (pieces, usage) = (new List<string>(), (AiChatUsage?)null);
        var why = await Providers.AskAsync(providers, "home", Toy, [new("system", "Tell stories."), new("user", "Once upon a time")], new() { MaxOutputTokens = 30 }, null, null, pieces.Add, u => usage = u, null, default);
        output.WriteLine($"{why}: {string.Concat(pieces)} {usage}");
        Assert.True(pieces.Count > 3, $"{pieces.Count} pieces");
        Assert.True(usage is { GeneratedTokens: > 3 }); // how much it read, our own server does not tell here yet (2027-01-02, Data knows)
        Assert.Equal("/v1/messages", rig.Brain.Activity.Requests[0].Route);
        Assert.Contains("nobody:1b", (await Assert.ThrowsAsync<IOException>(() => Providers.AskAsync(providers, "home", "nobody:1b", [new("user", "Hi")], new(), null, null, _ => { }, _ => { }, null, default))).Message);
    }

    [Fact]
    public void A_question_is_written_as_anthropic_wants_it()
    {
        byte[] png = [0x89, (byte)'P', 1, 2];
        var asked = Asked([new("system", "Be kind."), new("assistant", "Hello, traveller!"), new("user", "What is 2 + 2?") { Pictures = [AiChatPicture.FromFile(png)] },
            .. Tools.Told(new ToolStep("calculate", "Calculate", "{\"sum\":\"2 + 2\"}", "4", Before: "I'll work it out.")), new("assistant", ""), new("user", "<tool_response> is only a word here")],
            new() { MaxOutputTokens = 100, Temperature = 0.5f, TopP = 0.9f, Stops = ["END", "\n"] },
            ["""{"type":"function","function":{"name":"calculate","description":"Works out a sum","parameters":{"type":"object","properties":{"sum":{"type":"string"}},"required":["sum"]}}}"""], think: true);
        output.WriteLine(asked.ToString());
        foreach (var gone in (string[])["temperature", "top_p", "top_k"]) Assert.False(asked.TryGetProperty(gone, out _)); // refused since this version of the protocol
        Assert.Equal(("Be kind.", 100), (asked.GetProperty("system").GetString(), asked.GetProperty("max_tokens").GetInt32()));
        Assert.Equal(("adaptive", "summarized"), (asked.GetProperty("thinking").GetProperty("type").GetString(), asked.GetProperty("thinking").GetProperty("display").GetString()));
        Assert.Equal(["END"], asked.GetProperty("stop_sequences").EnumerateArray().Select(s => s.GetString()));
        var tool = Assert.Single(asked.GetProperty("tools").EnumerateArray());
        Assert.Equal(("calculate", "Works out a sum", "object"), (tool.GetProperty("name").GetString(), tool.GetProperty("description").GetString(), tool.GetProperty("input_schema").GetProperty("type").GetString()));

        var messages = asked.GetProperty("messages");
        Assert.Equal(["user", "assistant", "user", "assistant", "user", "user"], messages.EnumerateArray().Select(m => m.GetProperty("role").GetString())); // the user begins, and nothing is empty
        var picture = messages[2].GetProperty("content")[0];
        Assert.Equal(("image", "image/png", Convert.ToBase64String(png)), (picture.GetProperty("type").GetString(), picture.GetProperty("source").GetProperty("media_type").GetString(), picture.GetProperty("source").GetProperty("data").GetString()));
        var (before, call) = (messages[3].GetProperty("content")[0], messages[3].GetProperty("content")[1]);
        Assert.Equal(("I'll work it out.", "tool_use", "calculate", "2 + 2"), (before.GetProperty("text").GetString(), call.GetProperty("type").GetString(), call.GetProperty("name").GetString(), call.GetProperty("input").GetProperty("sum").GetString()));
        var result = messages[4].GetProperty("content")[0];
        Assert.Equal(("tool_result", call.GetProperty("id").GetString(), "4"), (result.GetProperty("type").GetString(), result.GetProperty("tool_use_id").GetString(), result.GetProperty("content").GetString()));
        Assert.Equal("<tool_response> is only a word here", messages[5].GetProperty("content")[0].GetProperty("text").GetString());

        // Newer models think without being asked to, and that counts towards the longest answer.
        var plain = Asked([new("user", "Hi")]);
        Assert.False(plain.TryGetProperty("thinking", out _));
        Assert.Equal(100 + ModelCatalogue.LongestThought, plain.GetProperty("max_tokens").GetInt32());
    }

    static (string Thought, string Text, List<AiToolCall> Calls, AiChatUsage? Usage, string? Reason) Read(string stop, params string[] middle)
    {
        var (thought, text, calls, usage) = (new StringBuilder(), new StringBuilder(), new List<AiToolCall>(), (AiChatUsage?)null);
        var answer = new AnthropicWords.Answer(t => thought.Append(t), t => text.Append(t), u => usage = u, calls.Add);
        string[] lines = ["""{"type":"message_start","message":{"id":"msg_1","usage":{"input_tokens":5,"cache_read_input_tokens":20,"cache_creation_input_tokens":3,"output_tokens":1}}}""", """{"type":"ping"}""", .. middle, stop, """{"type":"message_stop"}"""];
        foreach (var line in lines)
        {
            Assert.False(answer.Read("event: " + JsonDocument.Parse(line).RootElement.GetProperty("type").GetString()));
            if (answer.Read("data: " + line)) break;
            answer.Read("");
        }
        answer.End();
        return (thought.ToString(), text.ToString(), calls, usage, answer.Reason);
    }

    static string End(string reason) => $$$"""{"type":"message_delta","delta":{"stop_reason":"{{{reason}}}"},"usage":{"output_tokens":42}}""";

    [Fact]
    public void An_answer_is_read_with_its_thoughts_and_calls()
    {
        string[] middle =
        [
            """{"type":"content_block_start","index":0,"content_block":{"type":"thinking","thinking":""}}""", """{"type":"content_block_delta","index":0,"delta":{"type":"thinking_delta","thinking":"Hm."}}""",
            """{"type":"content_block_delta","index":0,"delta":{"type":"signature_delta","signature":"abc"}}""", """{"type":"content_block_stop","index":0}""",
            """{"type":"content_block_start","index":1,"content_block":{"type":"text","text":""}}""", """{"type":"content_block_delta","index":1,"delta":{"type":"text_delta","text":"Let me "}}""", """{"type":"content_block_delta","index":1,"delta":{"type":"text_delta","text":"look."}}""",
            """{"type":"content_block_start","index":2,"content_block":{"type":"tool_use","id":"t1","name":"weather","input":{}}}""", """{"type":"content_block_delta","index":2,"delta":{"type":"input_json_delta","partial_json":"{\"city\":"}}""", """{"type":"content_block_delta","index":2,"delta":{"type":"input_json_delta","partial_json":"\"Oslo\"}"}}""",
            """{"type":"content_block_start","index":3,"content_block":{"type":"tool_use","id":"t2","name":"clock","input":{}}}""",
        ];
        var told = Read(End("tool_use"), middle);
        Assert.Equal(("Hm.", "Let me look.", "stop"), (told.Thought, told.Text, told.Reason));
        Assert.Equal([("weather", """{"city":"Oslo"}"""), ("clock", "{}")], told.Calls.Select(c => (c.Name, c.ArgumentsJson)));
        Assert.Equal((28, 42), (told.Usage!.PromptTokens, told.Usage.GeneratedTokens)); // also what was kept from before
        var cut = Read(End("max_tokens"), middle);
        Assert.Equal("length", cut.Reason);
        Assert.Empty(cut.Calls); // the last one may be only half of it
        Assert.Equal("stop", Read(End("something_new")).Reason);
    }

    [Fact]
    public void A_refusal_and_an_error_in_the_middle_are_told()
    {
        Assert.Equal("The provider declined to answer this. It says: Not that.", Assert.Throws<HttpRequestException>(() =>
            Read("""{"type":"message_delta","delta":{"stop_reason":"refusal","stop_details":{"type":"refusal","category":"cyber","explanation":"Not that."}},"usage":{"output_tokens":1}}""")).Message);
        Assert.Equal("The provider declined to answer this.", Assert.Throws<HttpRequestException>(() => Read(End("refusal"))).Message);
        Assert.Equal("Overloaded", Assert.Throws<HttpRequestException>(() => Read("""{"type":"error","error":{"type":"overloaded_error","message":"Overloaded"}}""")).Message);
    }
}
