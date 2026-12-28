using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BrainSpawn.Brain;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using SpawnDev.AI.Server;
using Xunit.Abstractions;

namespace BrainSpawn.Server.Tests;

/// <summary>Models by their names at Ollama. The registry is one of our own with a 1 MB model; the real one is asked about large ones that nobody downloads here.</summary>
public sealed class OllamaNamesTests(ITestOutputHelper output)
{
    static readonly string? Device = Environment.GetEnvironmentVariable("BRAINSPAWN_DEVICE") is { Length: > 0 } name ? name : null;

    sealed class Registry : IAsyncDisposable
    {
        public Dictionary<string, byte[]> Models { get; } = [];
        public List<string> Asked { get; } = [];
        public OllamaModelSource Source { get; private set; } = null!;
        WebApplication _app = null!;

        public static async Task<Registry> StartAsync()
        {
            var registry = new Registry();
            var builder = WebApplication.CreateSlimBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            registry._app = builder.Build();
            registry._app.MapGet("/v2/{owner}/{model}/manifests/{tag}", (string owner, string model, string tag) =>
            {
                lock (registry.Asked) registry.Asked.Add($"{owner}/{model}:{tag}");
                return registry.Models.TryGetValue($"{owner}/{model}:{tag}", out var file)
                    ? Results.Json(new { schemaVersion = 2, layers = new[] { new { mediaType = "application/vnd.ollama.image.model", digest = DigestOf(file), size = file.Length } } }) : Results.NotFound();
            });
            registry._app.MapGet("/v2/{owner}/{model}/blobs/{digest}", (string digest) => registry.Models.Values.FirstOrDefault(f => DigestOf(f) == digest) is { } file ? Results.Bytes(file, enableRangeProcessing: true) : Results.NotFound());
            await registry._app.StartAsync();
            var at = registry._app.Urls.Single();
            registry.Source = new("the test", (owner, model, tag) => new($"{at}/v2/{owner}/{model}/manifests/{tag}"), (owner, model, digest) => new($"{at}/v2/{owner}/{model}/blobs/{digest}"));
            return registry;
        }

        static string DigestOf(byte[] file) => "sha256:" + Convert.ToHexStringLower(SHA256.HashData(file));
        public ValueTask DisposeAsync() => _app.DisposeAsync();
    }

    static async Task<byte[]> ToyAsync()
    {
        using var web = new HttpClient();
        return await web.GetByteArrayAsync("https://huggingface.co/mradermacher/TinyStories-656K-GGUF/resolve/main/TinyStories-656K.Q8_0.gguf");
    }

    static byte[] HeaderOnly(string kind)
    {
        using var file = new MemoryStream();
        using var write = new BinaryWriter(file);
        void Text(string text) { write.Write((ulong)text.Length); write.Write(Encoding.ASCII.GetBytes(text)); }
        write.Write("GGUF"u8); write.Write(3u); write.Write(0ul); write.Write(1ul);
        Text("general.architecture"); write.Write(8u); Text(kind);
        return file.ToArray();
    }

    static async Task<HttpResponseMessage> SendAsync(HttpClient client, string method, string path, HttpContent? content = null)
    {
        using var request = new HttpRequestMessage(new(method), path) { Content = content };
        request.Headers.Add("Origin", client.BaseAddress!.GetLeftPart(UriPartial.Authority));
        return await client.SendAsync(request);
    }

    static StringContent Json(object value) => new(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json");
    static async Task<List<ModelState>> StatesAsync(HttpClient window) => (await window.GetFromJsonAsync("/brain/models", BrainJson.Default.BrainState))!.Models;

    static async Task<string> AnswerAsync(HttpClient client, string path, string model)
    {
        using var response = await SendAsync(client, "POST", path, Json(new { model, stream = false, messages = new[] { new { role = "user", content = "Once upon a time" } }, options = new { num_predict = 20, temperature = 0 } }));
        var said = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, said);
        return JsonDocument.Parse(said).RootElement.GetProperty("message").GetProperty("content").GetString()!;
    }

    static async Task<OllamaFind?> FindAsync(HttpClient window, string name)
    {
        using var response = await window.GetAsync("/brain/models/ollama?name=" + Uri.EscapeDataString(name));
        return response.IsSuccessStatusCode ? await response.Content.ReadFromJsonAsync(BrainJson.Default.OllamaFind) : null;
    }

    [Fact]
    public async Task A_model_is_found_by_its_name_downloaded_remembered_and_deleted()
    {
        await using var registry = await Registry.StartAsync();
        var toy = await ToyAsync();
        registry.Models["library/stories:tiny"] = registry.Models["someone/Stories:latest"] = toy;
        await using var rig = await ServerRig.StartAsync(Device, ollama: registry.Source);
        using var window = await rig.WindowAsync();

        foreach (var name in new[] { "stories:tiny", "https://ollama.com/library/stories:tiny" })
        {
            var found = await FindAsync(window, name);
            output.WriteLine(found?.ToString());
            Assert.True(found is { WhyNot: null, Works: Works.Partly, Model: { Name: "stories:tiny", Title: "stories:tiny", About: "From Ollama's library.", Repo: "ollama.com/library/stories", File: "tiny", LongestChat: 512, CachePerToken: 512, OtherFormat: true, IsFromOllama: true } } && found.Model.Bytes == toy.Length);
        }
        Assert.True(await FindAsync(window, "someone/Stories") is { Model: { Name: "someone/Stories:latest", About: "By someone, from Ollama.", Repo: "ollama.com/someone/Stories", IsFromOllama: true } });
        lock (registry.Asked) registry.Asked.Clear();
        foreach (var (name, ours) in new[] { ("qwen3:0.6b-q8_0", ModelCatalogue.Known("qwen3:0.6b-q8_0")!), ("all-minilm", ModelCatalogue.ForSearch) }) // on our own list under these names
            Assert.True(await FindAsync(window, name) is { WhyNot: null, Works: Works.Checked } own && own.Model.Name == ours.Name && own.Model.Repo == ours.Repo && !own.Model.IsFromOllama);
        lock (registry.Asked) Assert.Empty(registry.Asked);
        using (var none = await window.GetAsync("/brain/models/ollama?name=nothing"))
            Assert.Equal((HttpStatusCode.NotFound, "Ollama has no model called \"nothing\", or the model isn't public."), (none.StatusCode, await none.Content.ReadAsStringAsync()));

        registry.Models["library/broken:latest"] = Encoding.ASCII.GetBytes("this is no model, although it says so in the registry");
        Assert.True(await FindAsync(window, "broken") is { Works: Works.No, WhyNot: ModelKinds.Damaged, Model.Name: "broken:latest" });

        var model = (await FindAsync(window, "stories:tiny"))!.Model;
        foreach (var wrong in new[] { model with { Name = "qwen3:0.6b-q8_0" }, model with { Name = "qwen3:0.6b-q8_0", Repo = "ollama.com/library/qwen3", File = "0.6b-q8_0" }, model with { Repo = "ollama.com/library/other" }, model with { File = "../x" }, model with { Name = "../x:tiny" } })
            Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(window, "POST", "/brain/models", JsonContent.Create(wrong, BrainJson.Default.ModelInfo))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(window, "POST", "/brain/models", JsonContent.Create(model, BrainJson.Default.ModelInfo))).StatusCode);
        Assert.True((await StatesAsync(window)).Single(m => m.Name == model.Name) is { Bytes: 0, Complete: false, Owner: null, Download: null } added && added.Other == model);
        Assert.Equal(HttpStatusCode.Accepted, (await SendAsync(window, "POST", "/brain/models/download?name=stories:tiny")).StatusCode);
        for (var i = 0; i < 300 && (await StatesAsync(window)).Single(m => m.Name == model.Name) is { Complete: false } state; i++) { Assert.Null(state.Download?.Error); await Task.Delay(100); }
        Assert.True((await StatesAsync(window)).Single(m => m.Name == model.Name) is { Complete: true, Download: null } here && here.Bytes == toy.Length);
        var answer = await AnswerAsync(window, "/brain/ai/api/chat", model.Name);
        Assert.True(answer.Length > 20, answer);

        await using (var next = new ModelsHost(new DataFolder(rig.DataPath), _ => { }, Device, () => [], registry.Source)) // the next start of the app
            Assert.True((await next.Brain.StateAsync()).Models.Single(m => m.Name == model.Name) is { Complete: true } again && again.Other == model);
        await rig.Brain.MoveAsync(Path.Combine(rig.DataPath, "elsewhere"), _ => { }); // it goes along
        Assert.True((await StatesAsync(window)).Single(m => m.Name == model.Name) is { Complete: true });
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(window, "DELETE", "/brain/models?name=stories:tiny")).StatusCode);
        Assert.DoesNotContain(await StatesAsync(window), m => m.Name == model.Name);
        Assert.Empty(Directory.GetFiles(rig.Brain.Folder));
        Assert.Equal("[]", File.ReadAllText(Path.Combine(rig.DataPath, "models.json")));
    }

    /// <summary>"ollama pull" and everything that is made for Ollama.</summary>
    [Fact]
    public async Task Another_program_pulls_by_the_name_and_what_cannot_run_is_refused_before_the_download()
    {
        await using var registry = await Registry.StartAsync();
        registry.Models["library/stories:latest"] = await ToyAsync();
        registry.Models["library/novel:latest"] = HeaderOnly("novel");
        registry.Models["library/search:latest"] = HeaderOnly("nomic-bert");
        registry.Models["library/broken:latest"] = Encoding.ASCII.GetBytes("this is no model, although it says so in the registry");
        await using var rig = await ServerRig.StartAsync(Device, ollama: registry.Source);
        await using var api = await ApiTests.StartAsync(rig, ApiTests.FreePort());
        using var client = new HttpClient { BaseAddress = new Uri(api.State.Address!) };
        async Task<string> PullAsync(string name) => await (await client.PostAsync("/api/pull", Json(new { model = name }))).Content.ReadAsStringAsync();
        if (OllamaFactAttribute.Program is { Length: > 0 } ollama)
        {
            using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(ollama, "pull stories") { RedirectStandardError = true, RedirectStandardOutput = true, Environment = { ["OLLAMA_HOST"] = client.BaseAddress.ToString() } })!;
            var said = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(60));
            Assert.True(process.ExitCode == 0, await said);
        }
        else Assert.Contains("success", await PullAsync("stories"));
        var tags = await client.GetStringAsync("/api/tags");
        Assert.Contains("\"stories:latest\"", tags);
        Assert.Contains(Convert.ToHexStringLower(SHA256.HashData(registry.Models["library/stories:latest"])), tags);
        Assert.Equal(await AnswerAsync(client, "/api/chat", "stories"), await AnswerAsync(client, "/api/chat", "stories:latest"));
        Assert.True((await rig.Brain.StateAsync()).Models.Single(m => m.Name == "stories:latest") is { Complete: true, Chat: 512, Other: { CachePerToken: 512, OtherFormat: true } }); // from its file

        foreach (var (name, why) in new[] { ("novel", "run this model yet"), ("search", "This model is for searching"), ("broken", "damaged"), ("nothing", "nothing\\u0027 not found"), ("hf.co/nomic-ai/nomic-embed-text-v1.5-GGUF:Q4_0", "This model is for searching") })
        {
            var said = await PullAsync(name);
            output.WriteLine($"{name}: {said}");
            Assert.Contains(why, said);
            Assert.DoesNotContain("success", said);
        }
        Assert.Equal(["stories:latest"], (await rig.Brain.StateAsync()).Models.Where(m => m.Other is not null).Select(m => m.Name)); // none of them is remembered
        Assert.Single(Directory.GetFiles(rig.Brain.Folder), f => !f.EndsWith(".meta", StringComparison.Ordinal));

        lock (registry.Asked) registry.Asked.Clear(); // a question never asks the registry
        using (var unknown = await SendAsync(client, "POST", "/api/chat", Json(new { model = "novel", stream = false, messages = new[] { new { role = "user", content = "Hello" } } }))) Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Empty(registry.Asked);
    }

    [Fact]
    public async Task The_real_registry_says_what_a_model_is_before_a_download()
    {
        await using var rig = await ServerRig.StartAsync(Device);
        using var window = await rig.WindowAsync();
        var (llama, tiny, pictures, other) = (await FindAsync(window, "llama3.2:1b"), await FindAsync(window, "tinyllama"), await FindAsync(window, "ministral-3:3b"), await FindAsync(window, "phi:2.7b"));
        output.WriteLine($"{llama}\n{tiny}\n{pictures}\n{other}");
        Assert.True(llama is { Works: Works.Checked, WhyNot: null, Model: { LongestChat: 131_072, KnowsTools: true, OtherFormat: false, Bytes: > 1_300_000_000 } });
        Assert.True(tiny is { Works: Works.Checked, WhyNot: null, Model: { Name: "tinyllama:latest", OtherFormat: false } });
        Assert.StartsWith("BrainSpawn can't run this model yet.", pictures!.WhyNot); // its file has the part for pictures inside
        Assert.StartsWith("BrainSpawn can't run this model yet.", other!.WhyNot);
    }
}
