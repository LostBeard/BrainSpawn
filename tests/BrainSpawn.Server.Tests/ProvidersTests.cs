using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using BrainSpawn.Brain;
using SpawnDev.AI;
using Xunit.Abstractions;

namespace BrainSpawn.Server.Tests;

/// <summary>Models that others run (Plans/outside-providers.md). The provider is a second BrainSpawn with a real small model, asked over the network in OpenAI's words.</summary>
public sealed class ProvidersTests(ITestOutputHelper output)
{
    const string Toy = "tinystories:260k", Secret = "sk-not-for-a-page-0123456789";
    static readonly string? Device = Environment.GetEnvironmentVariable("BRAINSPAWN_DEVICE") is { Length: > 0 } name ? name : null;

    /// <summary>As the page does it in the desktop app.</summary>
    sealed class Window(HttpClient http) : IProviders
    {
        public async Task<List<Provider>> ProvidersAsync() => (await http.GetFromJsonAsync("/brain/providers", BrainJson.Default.ListProvider))!;
        public async Task<List<ProviderModel>> ModelsAsync(Provider provider, CancellationToken stop = default) => JsonSerializer.Deserialize(await Good(await http.PostAsJsonAsync("/brain/providers/models", provider, BrainJson.Default.Provider, stop)), BrainJson.Default.ListProviderModel)!;
        public async Task SaveAsync(Provider provider) => await Good(await http.PutAsJsonAsync("/brain/providers", provider, BrainJson.Default.Provider));
        public async Task RemoveAsync(string id) => await Good(await http.DeleteAsync("/brain/providers?id=" + id));
        public Task<HttpResponseMessage> SendAsync(string id, string question, CancellationToken stop) =>
            http.SendAsync(new(HttpMethod.Post, "/brain/providers/ask?id=" + id) { Content = new StringContent(question, Encoding.UTF8, "application/json") }, HttpCompletionOption.ResponseHeadersRead, stop);

        static async Task<string> Good(HttpResponseMessage response)
        {
            var body = await response.Content.ReadAsStringAsync();
            return response.IsSuccessStatusCode ? body : throw new IOException(body.Length > 0 ? body : $"{(int)response.StatusCode} {response.RequestMessage?.RequestUri}");
        }
    }

    [Fact]
    public async Task A_model_that_runs_elsewhere_is_chosen_and_answers_and_the_key_stays_in_the_app()
    {
        await using var there = await ServerRig.StartAsync(Device);
        await using var api = await ApiTests.StartAsync(there, ApiTests.FreePort());
        using (var direct = new HttpClient { BaseAddress = new Uri(api.State.Address!) }) Assert.Equal(HttpStatusCode.OK, (await direct.PostAsJsonAsync("/api/pull", new { model = Toy, stream = false })).StatusCode);
        await using var here = await ServerRig.StartAsync(Device);
        using var http = await here.WindowAsync();
        http.DefaultRequestHeaders.Add("Origin", http.BaseAddress!.GetLeftPart(UriPartial.Authority)); // as a browser does
        var window = new Window(http);

        var provider = new Provider("home", "Home", api.State.Address!.Replace("http://", ""), Secret); // as people type it
        var models = await window.ModelsAsync(provider);
        output.WriteLine(string.Join(", ", models));
        Assert.Contains(models, m => m.Name == Toy);
        await window.SaveAsync(provider with { Models = [new(Toy)] });

        var kept = Assert.Single(await window.ProvidersAsync());
        Assert.Equal((null, true, api.State.Address + "/v1", Toy), (kept.Key, kept.HasKey, kept.Address, Assert.Single(kept.Models!).Name));
        Assert.DoesNotContain(Secret, await http.GetStringAsync("/brain/providers"));

        var (pieces, usage) = (new List<string>(), (AiChatUsage?)null);
        var why = await Providers.AskAsync(window, "home", Toy, [new("user", "Once upon a time")], new() { MaxOutputTokens = 30, Temperature = 0 }, null, null, pieces.Add, u => usage = u, null, default);
        output.WriteLine($"{why}: {string.Concat(pieces)} {usage}");
        Assert.Equal("length", why);
        Assert.True(pieces.Count > 3, $"{pieces.Count} pieces"); // not all at once
        Assert.NotNull(usage);

        // Saved again without the key, as a page does that was never told it.
        await window.SaveAsync(kept with { Name = "At home" });
        var files = new ProviderFiles(Path.Combine(here.DataPath, "providers"), _ => { });
        Assert.Equal(("At home", Secret), ((await files.ListAsync()).Single().Name, (await files.ListAsync()).Single().Key));
        // Another host must never get it.
        await window.SaveAsync(kept with { Address = "https://example.com/v1" });
        Assert.Null((await files.ListAsync()).Single().Key);

        await window.SaveAsync(provider);
        Assert.Contains("nobody:1b", (await Assert.ThrowsAsync<IOException>(() => Providers.AskAsync(window, "home", "nobody:1b", [new("user", "Hi")], new(), null, null, _ => { }, _ => { }, null, default))).Message);
        await api.DisposeAsync();
        Assert.Contains("can't be reached", (await Assert.ThrowsAsync<IOException>(() => Providers.AskAsync(window, "home", Toy, [new("user", "Hi")], new(), null, null, _ => { }, _ => { }, null, default))).Message);
        Assert.Contains("can't be reached", (await Assert.ThrowsAsync<IOException>(() => window.ModelsAsync(provider))).Message);
        await window.RemoveAsync("home");
        Assert.Empty(await window.ProvidersAsync());
        lock (here.Log) Assert.DoesNotContain(here.Log, line => line.Contains(Secret));
    }

    /// <summary>It asks for a tool, gets what the tool said, and answers with that.</summary>
    [ModelsFact]
    public Task A_model_that_runs_elsewhere_uses_a_tool_and_thinks_when_it_is_asked_to() => UsesAndThinksAsync("");

    [ModelsFact]
    public Task The_same_in_the_words_of_anthropic() => UsesAndThinksAsync("/v1/messages");

    async Task UsesAndThinksAsync(string words)
    {
        const string model = "qwen3:0.6b-q8_0", tool = """{"type":"function","function":{"name":"get_weather","description":"The weather in a city right now","parameters":{"type":"object","properties":{"city":{"type":"string"}},"required":["city"]}}}""";
        var folder = Directory.CreateTempSubdirectory("brainspawn-far-").FullName;
        try
        {
            void Log(string line) { try { output.WriteLine(line); } catch (InvalidOperationException) { } } // the test is over
            await using var brain = new NativeBrain(ModelsFactAttribute.Folder!, Log, Device, () => []) { LongestChat = 4096 };
            var data = new DataFolder(folder);
            data.Change(s => s.ApiPort = ApiTests.FreePort());
            await using var api = new ApiHost(brain, data, Log);
            await api.ApplyAsync();
            var providers = new Providers(new ProviderFiles(Path.Combine(folder, "providers"), Log), new HttpClient { Timeout = Timeout.InfiniteTimeSpan });
            await providers.SaveAsync(new("home", "Home", api.State.Address + words, Models: [new(model)]));

            List<AiChatMessage> chat = [new("user", "What is the weather in Oslo? Use the tool.")];
            var (calls, text) = (new List<AiToolCall>(), new StringBuilder());
            var why = await Providers.AskAsync(providers, "home", model, chat, new() { MaxOutputTokens = 400, Temperature = 0 }, [tool], null, p => text.Append(p), _ => { }, calls.Add, default);
            output.WriteLine($"{why}: {text} | {string.Join(", ", calls)}");
            var call = Assert.Single(calls);
            Assert.Equal("get_weather", call.Name);
            Assert.Contains("Oslo", call.ArgumentsJson);

            chat.AddRange(Tools.Told(new ToolStep(call.Name, "Weather", call.ArgumentsJson, "It is snowing in Oslo, minus 7 degrees.", Before: "")));
            text.Clear();
            why = await Providers.AskAsync(providers, "home", model, chat, new() { MaxOutputTokens = 400, Temperature = 0 }, [tool], null, p => text.Append(p), _ => { }, null, default);
            output.WriteLine($"{why}: {text}");
            Assert.Contains("7", text.ToString());

            var thought = new StringBuilder();
            async Task ThinkAsync(bool think)
            {
                thought.Clear();
                text.Clear();
                await Providers.AskAsync(providers, "home", model, [new("user", "What is 3 + 4?")], new() { MaxOutputTokens = 600, Temperature = 0 }, null, p => thought.Append(p), p => text.Append(p), _ => { }, null, default, think);
                output.WriteLine($"{think}: {thought} | {text}");
                Assert.Contains("7", text.ToString());
            }
            await ThinkAsync(true);
            Assert.True(thought.Length > 20, "It did not think.");
            await ThinkAsync(false);
            Assert.Equal(0, thought.Length);
        }
        finally { try { Directory.Delete(folder, true); } catch (IOException) { } }
    }

    [Theory]
    [InlineData("api.example.com", "https://api.example.com/v1")]
    [InlineData(" https://openrouter.ai/api/v1/ ", "https://openrouter.ai/api/v1")]
    [InlineData("https://api.example.com/v1/chat/completions", "https://api.example.com/v1")]
    [InlineData("localhost:1234", "http://localhost:1234/v1")]
    [InlineData("api.anthropic.com", "https://api.anthropic.com/v1/messages")]
    [InlineData("https://api.anthropic.com/v1/", "https://api.anthropic.com/v1/messages")]
    [InlineData("https://api.anthropic.com/v1/messages", "https://api.anthropic.com/v1/messages")]
    [InlineData("https://example.com/claude/v1/Messages/", "https://example.com/claude/v1/messages")]
    [InlineData("192.168.1.20:8000/v1", "http://192.168.1.20:8000/v1")]
    [InlineData("ftp://example.com", null)]
    [InlineData("https://me:secret@example.com", null)]
    [InlineData("", null)]
    public void An_address_is_taken_as_people_type_it(string typed, string? address) => Assert.Equal(address, Provider.AddressOf(typed));

    [Fact]
    public void Nothing_goes_unencrypted_beyond_the_own_network()
    {
        foreach (var near in (string[])["http://localhost:1234/v1", "http://127.0.0.1/v1", "http://10.0.0.5/v1", "http://172.20.1.1/v1", "http://[fd00::1]:8000/v1", "http://tower:8000/v1", "http://tower.local/v1"]) Assert.Null(Provider.WhyNot(near));
        foreach (var far in (string[])["http://api.example.com/v1", "http://8.8.8.8/v1", "http://172.32.0.1/v1", "http://192.169.0.1/v1"])
        {
            Assert.NotNull(Provider.WhyNot(far));
            Assert.Null(Provider.Checked(new("far", "Far", far)));
        }
    }

    [Fact]
    public void Each_kind_of_provider_describes_its_models_in_its_own_way()
    {
        var router = Provider.ModelsIn("""{"data":[{"id":"a/seer","name":"The Seer","context_length":131072,"architecture":{"input_modalities":["text","image"],"output_modalities":["text"]},"supported_parameters":["tools","temperature"]},{"id":"a/painter","architecture":{"input_modalities":["text"],"output_modalities":["image"]}}]}""");
        Assert.Equal(new ProviderModel("a/seer", "The Seer", 131072, true, true, false), Assert.Single(router));
        Assert.Equal(new ProviderModel("m", null, 8192), Assert.Single(Provider.ModelsIn("""{"object":"list","data":[{"id":"m","object":"model","max_model_len":8192}]}"""))); // vLLM
        Assert.Equal(new ProviderModel("x.gguf", null, 4096), Assert.Single(Provider.ModelsIn("""{"object":"list","data":[{"id":"x.gguf","meta":{"n_ctx_train":4096}}]}"""))); // llama.cpp
        var anthropic = Provider.ModelsIn("""{"data":[{"type":"model","id":"claude-a","display_name":"Claude A","max_input_tokens":1000000,"max_tokens":128000,"capabilities":{"image_input":{"supported":true},"thinking":{"supported":true,"types":{"enabled":{"supported":false},"adaptive":{"supported":true}}}}},{"id":"claude-b","display_name":"Claude B","max_input_tokens":200000,"capabilities":{"image_input":{"supported":false},"thinking":{"supported":true,"types":{"enabled":{"supported":true},"adaptive":{"supported":false}}}}}],"has_more":false}""");
        Assert.Equal([new("claude-a", "Claude A", 1_000_000, true, null, true), new("claude-b", "Claude B", 200_000, false, null, false)], anthropic);
        Assert.Empty(Provider.ModelsIn("""{"hello":1}"""));
    }
}
