using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using BrainSpawn.Brain;
using SpawnDev.AI;
using Xunit.Abstractions;

namespace BrainSpawn.Server.Tests;

/// <summary>A model of an outside provider is asked in OpenAI's words (Plans/outside-providers.md). The provider here is BrainSpawn's own address for other programs, with a real small model.</summary>
public sealed class OpenAiWordsTests(ITestOutputHelper output)
{
    const string Toy = "tinystories:260k";
    static readonly string? Device = Environment.GetEnvironmentVariable("BRAINSPAWN_DEVICE") is { Length: > 0 } name ? name : null;

    static async Task<(HttpStatusCode Status, string Body, OpenAiWords.Answer Answer)> AskAsync(HttpClient provider, string question, OpenAiWords.Answer answer)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/chat/completions") { Content = new StringContent(question, Encoding.UTF8, "application/json") };
        using var response = await provider.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
        if (!response.IsSuccessStatusCode) return (response.StatusCode, await response.Content.ReadAsStringAsync(), answer);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync());
        while (await reader.ReadLineAsync() is { } line) if (answer.Read(line)) break;
        answer.End();
        return (response.StatusCode, "", answer);
    }

    [Fact]
    public async Task A_provider_answers_piece_by_piece_and_says_what_it_read_and_wrote()
    {
        await using var rig = await ServerRig.StartAsync(Device);
        await using var api = await ApiTests.StartAsync(rig, ApiTests.FreePort());
        using var provider = new HttpClient { BaseAddress = new Uri(api.State.Address!) };
        Assert.Equal(HttpStatusCode.OK, (await provider.PostAsJsonAsync("/api/pull", new { model = Toy, stream = false })).StatusCode);

        var (pieces, usage) = (new List<string>(), (AiChatUsage?)null);
        AiChatMessage[] chat = [new("user", "Once upon a time")];
        var told = await AskAsync(provider, OpenAiWords.Question(Toy, chat, new() { MaxOutputTokens = 30, Temperature = 0 }, null), new(null, pieces.Add, u => usage = u, null));
        output.WriteLine($"{told.Status} {told.Body} {string.Concat(pieces)} | {told.Answer.Reason} {usage}");
        Assert.Equal((HttpStatusCode.OK, "length"), (told.Status, told.Answer.Reason));
        Assert.True(pieces.Count > 3, $"{pieces.Count} pieces");
        Assert.True(usage is { Timings: { } } counted && counted.ToString().Length > 0);

        // The same words as Ollama's way gives.
        var same = new StringBuilder();
        using (var response = await provider.PostAsync("/api/chat", new StringContent(OllamaWords.Question(Toy, chat, new() { MaxOutputTokens = 30, Temperature = 0 }, false, null))))
        {
            var other = new OllamaWords.Answer(null, text => same.Append(text), _ => { }, null);
            foreach (var line in (await response.Content.ReadAsStringAsync()).Split('\n')) other.Read(line);
        }
        Assert.Equal(same.ToString(), string.Concat(pieces));

        var none = await AskAsync(provider, OpenAiWords.Question("nobody:1b", chat, new(), null), new(null, _ => { }, _ => { }, null));
        output.WriteLine($"{none.Status}: {OpenAiWords.Refusal((int)none.Status, none.Body)}");
        Assert.Contains("nobody:1b", OpenAiWords.Refusal((int)none.Status, none.Body)); // in the provider's own words
    }

    [Fact]
    public void What_a_tool_was_asked_and_said_goes_over_as_openai_wants_it()
    {
        AiChatMessage[] chat = [new("user", "What is 2 + 2?"), .. Tools.Told(new ToolStep("calculate", "Calculate", "{\"sum\":\"2 + 2\"}", "4", Before: "I'll work it out.")), new("assistant", "4"), new("user", "<tool_response> is only a word here")];
        var messages = JsonDocument.Parse(OpenAiWords.Question("m", chat, new(), null)).RootElement.GetProperty("messages");
        Assert.Equal(["user", "assistant", "tool", "assistant", "user"], messages.EnumerateArray().Select(m => m.GetProperty("role").GetString()));
        var call = messages[1].GetProperty("tool_calls")[0];
        Assert.Equal("I'll work it out.", messages[1].GetProperty("content").GetString());
        Assert.Equal("calculate", call.GetProperty("function").GetProperty("name").GetString());
        Assert.Equal("2 + 2", JsonDocument.Parse(call.GetProperty("function").GetProperty("arguments").GetString()!).RootElement.GetProperty("sum").GetString());
        Assert.Equal((call.GetProperty("id").GetString(), "4"), (messages[2].GetProperty("tool_call_id").GetString(), messages[2].GetProperty("content").GetString()));
        Assert.Equal("<tool_response> is only a word here", messages[4].GetProperty("content").GetString());
    }

    [Fact]
    public void A_call_in_pieces_is_passed_on_whole()
    {
        var calls = new List<AiToolCall>();
        var thought = new StringBuilder();
        var answer = new OpenAiWords.Answer(t => thought.Append(t), _ => { }, _ => { }, calls.Add);
        foreach (var line in (string[])[
            ": keep-alive", "",
            """data: {"choices":[{"delta":{"role":"assistant","content":null,"reasoning_content":"Hm."}}]}""",
            """data: {"choices":[{"delta":{"tool_calls":[{"index":0,"id":"a","type":"function","function":{"name":"weather","arguments":""}}]}}]}""",
            """data: {"choices":[{"delta":{"tool_calls":[{"index":0,"function":{"arguments":"{\"city\":"}}]}}]}""",
            """data: {"choices":[{"delta":{"tool_calls":[{"index":0,"function":{"arguments":"\"Rome\"}"}}]}}]}""",
            """data: {"choices":[{"delta":{},"finish_reason":"tool_calls"}]}"""]) Assert.False(answer.Read(line));
        Assert.Empty(calls);
        Assert.True(answer.Read("data: [DONE]"));
        Assert.Equal(("weather", "{\"city\":\"Rome\"}"), (Assert.Single(calls).Name, calls[0].ArgumentsJson));
        Assert.Equal(("Hm.", "stop"), (thought.ToString(), answer.Reason));
        Assert.Equal("No credit left.", Assert.Throws<HttpRequestException>(() => new OpenAiWords.Answer(null, _ => { }, _ => { }, null).Read("""data: {"error":{"message":"No credit left."}}""")).Message);
    }
}
