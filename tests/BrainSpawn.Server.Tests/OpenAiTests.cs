using System.ClientModel;
using System.Text;
using System.Text.Json;
using BrainSpawn.Brain;
using OpenAI;
using OpenAI.Chat;
using OpenAI.Responses;
using Xunit.Abstractions;

#pragma warning disable OPENAI001 // OpenAI calls its Responses client "for evaluation"

namespace BrainSpawn.Server.Tests;

/// <summary>Runs only with a folder in BRAINSPAWN_TEST_MODELS that has Qwen3 0.6B as BrainSpawn downloads it: the toy cannot call tools.</summary>
public sealed class ModelsFactAttribute : FactAttribute
{
    public static string? Folder => Environment.GetEnvironmentVariable("BRAINSPAWN_TEST_MODELS");
    public ModelsFactAttribute() { if (Folder is not { Length: > 0 }) Skip = "Needs a real model: set BRAINSPAWN_TEST_MODELS to a models folder with Qwen3 0.6B"; }
}

/// <summary>OpenAI's own library against the listener for other programs: the Responses client, the old completions, and tools.</summary>
public sealed class OpenAiTests(ITestOutputHelper output)
{
    const string Toy = "tinystories:260k", Qwen = "qwen3:0.6b-q8_0";
    static readonly string? Device = Environment.GetEnvironmentVariable("BRAINSPAWN_DEVICE") is { Length: > 0 } name ? name : null;

    static OpenAIClient Client(string address) => new(new ApiKeyCredential("anything"), new OpenAIClientOptions { Endpoint = new Uri(address + "/v1") });

    static CreateResponseOptions Options(string model, int most, params ResponseItem[] items)
    {
        var options = new CreateResponseOptions { Model = model, Temperature = 0, MaxOutputTokenCount = most };
        foreach (var item in items) options.InputItems.Add(item);
        return options;
    }

    static async Task<(ResponseResult Last, string Text, int Pieces)> StreamAsync(ResponsesClient client, CreateResponseOptions options)
    {
        options.StreamingEnabled = true;
        var (last, text, pieces) = ((ResponseResult?)null, new StringBuilder(), 0);
        await foreach (var update in await client.CreateResponseStreamingAsync(options))
            switch (update)
            {
                case StreamingResponseOutputTextDeltaUpdate delta: text.Append(delta.Delta); pieces++; break;
                case StreamingResponseCompletedUpdate end: last = end.Response; break;
                case StreamingResponseIncompleteUpdate end: last = end.Response; break;
                case StreamingResponseFailedUpdate end: last = end.Response; break;
            }
        return (last ?? throw new InvalidOperationException("The stream had no end."), text.ToString(), pieces);
    }

    static string TextOf(ResponseResult response) => string.Concat(response.OutputItems.OfType<MessageResponseItem>().SelectMany(m => m.Content).Select(c => c.Text));

    [Fact]
    public async Task The_responses_client_and_old_completions_get_the_same_answer_whole_and_in_pieces()
    {
        await using var rig = await ServerRig.StartAsync(Device);
        await using var api = await ApiTests.StartAsync(rig, ApiTests.FreePort());
        using var http = new HttpClient { BaseAddress = new Uri(api.State.Address!) };
        async Task<(int Status, string Body)> Post(string path, object body)
        {
            var answer = await http.PostAsync(path, new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"));
            return ((int)answer.StatusCode, await answer.Content.ReadAsStringAsync());
        }
        var client = Client(api.State.Address!).GetResponsesClient();
        var question = ResponseItem.CreateUserMessageItem("Tell me about a dog");
        Assert.Equal(404, (await Assert.ThrowsAsync<ClientResultException>(() => client.CreateResponseAsync(Options(Toy, 40, question)))).Status);
        Assert.Equal(404, (await Post("/v1/completions", new { model = Toy, prompt = "Tell me about a dog" })).Status);
        Assert.Equal(200, (await Post("/api/pull", new { model = Toy, stream = false })).Status);

        var whole = (await client.CreateResponseAsync(Options(Toy, 40, question))).Value;
        output.WriteLine($"{whole.Status}, {whole.Usage.OutputTokenCount} tokens: {TextOf(whole)}");
        Assert.Equal((ResponseStatus.Incomplete, 40), (whole.Status, whole.Usage.OutputTokenCount));
        Assert.NotEmpty(TextOf(whole));
        var streamed = await StreamAsync(client, Options(Toy, 40, question));
        Assert.Equal((TextOf(whole), TextOf(whole), ResponseStatus.Incomplete), (streamed.Text, TextOf(streamed.Last), streamed.Last.Status));
        Assert.True(streamed.Pieces > 10, $"The answer came in {streamed.Pieces} pieces.");

        var earlier = Options(Toy, 40, question);
        earlier.PreviousResponseId = whole.Id;
        var refused = await Assert.ThrowsAsync<ClientResultException>(() => client.CreateResponseAsync(earlier));
        Assert.Equal(400, refused.Status);
        Assert.Contains("keeps no conversations", refused.Message);

        var completion = await Post("/v1/completions", new { model = Toy, prompt = "Tell me about a dog", max_tokens = 40, temperature = 0 });
        Assert.Equal(200, completion.Status);
        Assert.Equal(TextOf(whole), JsonDocument.Parse(completion.Body).RootElement.GetProperty("choices")[0].GetProperty("text").GetString());
    }

    /// <summary>A call, its result, and the answer from it: with both of OpenAI's clients, as agents do it.</summary>
    [ModelsFact]
    public async Task A_real_model_calls_a_tool_and_uses_its_result()
    {
        var said = new List<string>();
        await using var brain = new NativeBrain(ModelsFactAttribute.Folder!, line => { lock (said) said.Add(line); }, Device);
        await using var api = await ApiServer.StartAsync(brain, ApiTests.FreePort());
        var schema = BinaryData.FromString("""{"type":"object","properties":{"city":{"type":"string"}},"required":["city"]}""");
        const string Question = "What is the weather in Paris? Use the tool.", Weather = "18 degrees, light rain";

        var responses = Client(api.Address).GetResponsesClient();
        CreateResponseOptions Ask(params ResponseItem[] items)
        {
            var options = Options(Qwen, 200, items);
            options.Tools.Add(ResponseTool.CreateFunctionTool("get_weather", schema, false, "The weather of a city now"));
            return options;
        }
        var question = ResponseItem.CreateUserMessageItem(Question);
        var first = await StreamAsync(responses, Ask(question));
        var call = Assert.Single(first.Last.OutputItems.OfType<FunctionCallResponseItem>());
        output.WriteLine($"Responses: {call.FunctionName} {call.FunctionArguments}");
        Assert.Equal(("get_weather", "Paris"), (call.FunctionName, JsonDocument.Parse(call.FunctionArguments).RootElement.GetProperty("city").GetString()));
        var second = await StreamAsync(responses, Ask(question, call, ResponseItem.CreateFunctionCallOutputItem(call.CallId, Weather)));
        output.WriteLine(second.Text);
        Assert.Equal(ResponseStatus.Completed, second.Last.Status);
        Assert.Contains("18", second.Text);

        var chat = Client(api.Address).GetChatClient(Qwen);
        var options = new ChatCompletionOptions { Temperature = 0, MaxOutputTokenCount = 200, Tools = { ChatTool.CreateFunctionTool("get_weather", "The weather of a city now", schema) } };
        var (id, name, arguments, reason) = ("", "", new StringBuilder(), (ChatFinishReason?)null);
        await foreach (var update in chat.CompleteChatStreamingAsync([new UserChatMessage(Question)], options))
        {
            reason = update.FinishReason ?? reason;
            foreach (var part in update.ToolCallUpdates)
            {
                (id, name) = (part.ToolCallId ?? id, part.FunctionName ?? name);
                arguments.Append(part.FunctionArgumentsUpdate);
            }
        }
        output.WriteLine($"Chat: {name} {arguments}");
        Assert.Equal((ChatFinishReason.ToolCalls, "get_weather", "Paris"), (reason, name, JsonDocument.Parse(arguments.ToString()).RootElement.GetProperty("city").GetString()));
        var made = new AssistantChatMessage([ChatToolCall.CreateFunctionToolCall(id, name, BinaryData.FromString(arguments.ToString()))]);
        var answer = (await chat.CompleteChatAsync([new UserChatMessage(Question), made, new ToolChatMessage(id, Weather)], options)).Value;
        output.WriteLine(answer.Content[0].Text);
        Assert.Contains("18", answer.Content[0].Text);
    }
}
