using System.ClientModel;
using System.Diagnostics;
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

/// <summary>Needs both: Ollama's program (<see cref="OllamaFactAttribute"/>) and a real model.</summary>
public sealed class OllamaModelsFactAttribute : FactAttribute
{
    public OllamaModelsFactAttribute() { if (OllamaFactAttribute.Program is not { Length: > 0 } || ModelsFactAttribute.Folder is not { Length: > 0 }) Skip = "Needs BRAINSPAWN_OLLAMA and BRAINSPAWN_TEST_MODELS"; }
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

    /// <summary>A program that searches: with OpenAI's own client and Ollama's routes. Real texts, the real model (90 MB, kept in the folder of the test models).</summary>
    [ModelsFact]
    public async Task Other_programs_turn_texts_into_numbers()
    {
        const string Model = "all-minilm";
        string[] Kept(string folder) => [.. Directory.GetFiles(folder, "*MiniLM*")];
        await using var rig = await ServerRig.StartAsync(Device);
        await using var api = await ApiTests.StartAsync(rig, ApiTests.FreePort());
        Directory.CreateDirectory(rig.Brain.Folder);
        foreach (var file in Kept(ModelsFactAttribute.Folder!)) File.Copy(file, Path.Combine(rig.Brain.Folder, Path.GetFileName(file)));
        using var http = new HttpClient { BaseAddress = new Uri(api.State.Address!) };
        async Task<(int Status, JsonElement Body)> Ask(HttpMethod method, string path, object body)
        {
            var answer = await http.SendAsync(new(method, path) { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") });
            var text = await answer.Content.ReadAsStringAsync();
            return ((int)answer.StatusCode, text.Length > 0 ? JsonDocument.Parse(text).RootElement : default);
        }
        async Task<string[]> Names() => [.. (await Ask(HttpMethod.Get, "/api/tags", new { })).Body.GetProperty("models").EnumerateArray().Select(m => m.GetProperty("name").GetString()!)];
        Assert.Equal(200, (await Ask(HttpMethod.Post, "/api/pull", new { model = Model, stream = false })).Status);
        if (Kept(ModelsFactAttribute.Folder!).Length == 0) foreach (var file in Kept(rig.Brain.Folder)) File.Copy(file, Path.Combine(ModelsFactAttribute.Folder!, Path.GetFileName(file)));
        Assert.Contains(await Names(), n => n.StartsWith(Model));

        string[] texts = ["A dog runs in the park", "A puppy is playing outside", "The invoice is due on Friday"];
        var client = Client(api.State.Address!).GetEmbeddingClient(Model);
        var made = (await client.GenerateEmbeddingsAsync(texts)).Value;
        var numbers = made.Select(e => e.ToFloats().ToArray()).ToArray();
        static double Like(float[] a, float[] b) => a.Zip(b, (x, y) => (double)x * y).Sum();
        var (near, far) = (Like(numbers[0], numbers[1]), Like(numbers[0], numbers[2]));
        output.WriteLine($"dog and puppy {near:N4}, dog and invoice {far:N4}, {made.Usage.InputTokenCount} tokens");
        Assert.All(numbers, n => Assert.Equal((384, 1.0), (n.Length, Math.Round(Like(n, n), 3))));
        Assert.True(near > far + 0.2, $"{near} and {far}");
        Assert.True(made.Usage.InputTokenCount > 0);
        var (status, body) = await Ask(HttpMethod.Post, "/api/embed", new { model = Model, input = texts });
        Assert.Equal(200, status);
        var same = body.GetProperty("embeddings").EnumerateArray().Select(v => v.EnumerateArray().Select(x => x.GetSingle()).ToArray()).ToArray();
        Assert.All(numbers.Zip(same), pair => Assert.True(Like(pair.First, pair.Second) > 0.9999));
        Assert.Equal(200, (await Ask(HttpMethod.Post, "/api/embeddings", new { model = Model, prompt = texts[0] })).Status);

        var refused = await Ask(HttpMethod.Post, "/api/chat", new { model = Model, messages = new[] { new { role = "user", content = "Hello" } } });
        Assert.Equal((400, true), (refused.Status, refused.Body.GetProperty("error").GetString()!.Contains("does not support chat")));
        Assert.Equal(200, (await Ask(HttpMethod.Delete, "/api/delete", new { model = Model })).Status);
        Assert.Empty(Kept(rig.Brain.Folder));
        Assert.DoesNotContain(await Names(), n => n.StartsWith(Model));
        Assert.Equal(404, (await Ask(HttpMethod.Post, "/api/embed", new { model = Model, input = texts })).Status);
    }

    /// <summary>"ollama run" lets a model think that can, and shows it: as with Ollama, because /api/show says so.</summary>
    [OllamaModelsFact]
    public async Task Ollamas_own_program_shows_what_a_model_thinks()
    {
        await using var brain = new NativeBrain(ModelsFactAttribute.Folder!, _ => { }, Device);
        var port = ApiTests.FreePort();
        await using var api = await ApiServer.StartAsync(brain, port);
        async Task<string> RunAsync(params string[] arguments)
        {
            using var process = Process.Start(new ProcessStartInfo(OllamaFactAttribute.Program!, arguments)
            {
                RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
                Environment = { ["OLLAMA_HOST"] = $"127.0.0.1:{port}" },
            })!;
            process.StandardInput.Close();
            var (text, errors) = (process.StandardOutput.ReadToEndAsync(), process.StandardError.ReadToEndAsync());
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(100));
            Assert.True(process.ExitCode == 0, await errors);
            output.WriteLine($"ollama {string.Join(' ', arguments)}: {await text}");
            return await text;
        }
        var thought = await RunAsync("run", Qwen, "Say hello.");
        Assert.Matches("(?s)^Thinking\\.\\.\\..{40,}\\.\\.\\.done thinking\\..*\\w", thought);
        var plain = await RunAsync("run", Qwen, "--think=false", "Say hello.");
        Assert.DoesNotContain("hinking", plain);
        Assert.Contains("ello", plain);
    }

    /// <summary>Only CUDA says how much memory is free. Elsewhere the app sets the limit, or one model after the other is loaded until nothing goes any more.</summary>
    [ModelsFact]
    public async Task A_chip_that_does_not_say_what_is_free_gets_a_limit()
    {
        var said = new List<string>();
        await using var brain = new NativeBrain(ModelsFactAttribute.Folder!, line => { lock (said) said.Add(line); }, "cpu");
        await using var api = await ApiServer.StartAsync(brain, ApiTests.FreePort());
        await Client(api.Address).GetChatClient("tinystories:260k").CompleteChatAsync([new UserChatMessage("Hello")], new ChatCompletionOptions { MaxOutputTokenCount = 5 });
        lock (said)
        {
            Assert.Contains(said, l => l.Contains("the engine runs on"));
            Assert.DoesNotContain(said, l => l.Contains("no model is ever dropped"));
        }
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
