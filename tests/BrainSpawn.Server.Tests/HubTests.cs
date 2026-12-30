using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using BrainSpawn.Brain;
using SpawnDev.AI.Server;
using Xunit.Abstractions;

namespace BrainSpawn.Server.Tests;

/// <summary>Models that are not ours, from the real Hugging Face: one of less than 1 MB.</summary>
public sealed class HubTests(ITestOutputHelper output)
{
    const string Repo = "mradermacher/TinyStories-656K-GGUF", Name = $"hf.co/{Repo}:Q8_0";
    static readonly string? Device = Environment.GetEnvironmentVariable("BRAINSPAWN_DEVICE") is { Length: > 0 } name ? name : null;

    static async Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string path, HttpContent? content = null)
    {
        using var request = new HttpRequestMessage(method, path) { Content = content };
        request.Headers.Add("Origin", client.BaseAddress!.GetLeftPart(UriPartial.Authority));
        return await client.SendAsync(request);
    }

    static StringContent Json(object value) => new(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json");

    static async Task<ModelState?> StateAsync(HttpClient window, string name) => (await window.GetFromJsonAsync("/brain/models", BrainJson.Default.BrainState))!.Models.FirstOrDefault(m => m.Name == name);

    async Task<string> AnswerAsync(HttpClient client, string path, string model)
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = Json(new { model, stream = false, messages = new[] { new { role = "user", content = "Once upon a time" } }, options = new { num_predict = 40 } }) };
        request.Headers.Add("Origin", client.BaseAddress!.GetLeftPart(UriPartial.Authority));
        using var response = await client.SendAsync(request, stop.Token);
        var said = await response.Content.ReadAsStringAsync();
        output.WriteLine($"{(int)response.StatusCode} {said[..Math.Min(600, said.Length)]}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonDocument.Parse(said).RootElement.GetProperty("message").GetProperty("content").GetString()!;
    }

    [Fact]
    public async Task A_model_from_a_search_is_added_downloaded_remembered_and_forgotten()
    {
        await using var rig = await ServerRig.StartAsync(Device);
        using var window = await rig.WindowAsync();
        using var web = new HttpClient();
        var hub = new HuggingFaceModels(web);
        var file = (await hub.FilesAsync(Repo)).Single(f => f.Name == Name);
        var model = ModelInfo.From(file, await hub.StartOfAsync(file.Repo, file.File));
        output.WriteLine(model.ToString());
        Assert.True(model is { Title: "TinyStories-656K Q8_0", CachePerToken: > 0, LongestChat: 512 });

        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(window, HttpMethod.Post, "/brain/models/download?name=" + Uri.EscapeDataString(Name))).StatusCode); // unknown so far
        foreach (var wrong in new[] { model with { Name = "qwen3:0.6b-q8_0" }, model with { Repo = "../../etc" }, model with { File = "setup.exe" }, model with { Eyes = "../../eyes.gguf" }, model with { Drafts = "C:/drafts.gguf" } })
            Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(window, HttpMethod.Post, "/brain/models", JsonContent.Create(wrong, BrainJson.Default.ModelInfo))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(window, HttpMethod.Post, "/brain/models", JsonContent.Create(model, BrainJson.Default.ModelInfo))).StatusCode);
        Assert.True(await StateAsync(window, Name) is { Bytes: 0, Complete: false, Fits: true, TooLarge: false, Owner: null, Chat: 512, Download: null } added && added.Other == model);

        Assert.Equal(HttpStatusCode.Accepted, (await SendAsync(window, HttpMethod.Post, "/brain/models/download?name=" + Uri.EscapeDataString(Name))).StatusCode);
        for (var i = 0; i < 300 && await StateAsync(window, Name) is { Complete: false } state; i++) { Assert.Null(state.Download?.Error); await Task.Delay(100); }
        Assert.True(await StateAsync(window, Name) is { Complete: true, Download: null } here && here.Bytes == file.SizeBytes);
        Assert.True((await AnswerAsync(window, "/brain/ai/api/chat", Name)).Length > 20);

        // What it really took is remembered, and from the next start on that decides whether it may not fit. Nobody has a chip with a petabyte.
        var sizes = Path.Combine(rig.DataPath, "sizes.json");
        for (var i = 0; i < 50 && !File.Exists(sizes); i++) await Task.Delay(100); // written after the answer
        var real = JsonSerializer.Deserialize<Dictionary<string, RealSize>>(File.ReadAllText(sizes), BrainJson.Default.Options)!;
        output.WriteLine(string.Join("\n", real));
        var (key, took) = Assert.Single(real);
        Assert.True(took.File == file.SizeBytes && took.Bytes > file.SizeBytes / 2 && took.Chat > 0, took.ToString());
        Assert.False((await StateAsync(window, Name))!.TooLarge);
        await File.WriteAllTextAsync(sizes, JsonSerializer.Serialize(new Dictionary<string, RealSize> { [key] = took with { Bytes = 1L << 50 } }, BrainJson.Default.Options));
        await using (var next = new ModelsHost(new DataFolder(rig.DataPath), _ => { }, Device, () => []))
            Assert.True((await next.Brain.StateAsync()).Models.Single(m => m.Name == Name).TooLarge);

        await using (var next = new ModelsHost(new DataFolder(rig.DataPath), _ => { }, Device, () => [])) // the next start of the app
            Assert.True((await next.Brain.StateAsync()).Models.Single(m => m.Name == Name) is { Complete: true } again && again.Other == model with { LookedInto = true, OtherFormat = true }); // now its whole header was read
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(window, HttpMethod.Delete, "/brain/models?name=" + Uri.EscapeDataString(Name))).StatusCode);
        Assert.Null(await StateAsync(window, Name));
        Assert.Empty(Directory.GetFiles(rig.Brain.Folder));
        Assert.Equal("[]", File.ReadAllText(Path.Combine(rig.DataPath, "models.json")));
    }

    [Fact]
    public async Task Downloads_run_one_after_the_other_can_be_stopped_and_say_why_they_failed()
    {
        await using var rig = await ServerRig.StartAsync(Device);
        var brain = rig.Brain;
        async Task<ModelState> Of(string name) => (await brain.StateAsync()).Models.Single(m => m.Name == name);
        async Task<ModelState> UntilAsync(string name, Func<ModelState, bool> done)
        {
            for (var i = 0; ; i++)
            {
                var state = await Of(name);
                if (done(state)) return state;
                Assert.True(i < 300, $"{state} after 30 s.");
                await Task.Delay(100);
            }
        }
        var (large, second) = (ModelCatalogue.All.Single(m => m.Title == "Qwen3 1.7B"), ModelCatalogue.All.Single(m => m.Title == "SmolLM2 360M"));
        Assert.True(await brain.DownloadAsync(large.Name) && await brain.DownloadAsync(second.Name) && await brain.DownloadAsync(large.Name)); // asked for twice is once
        var running = await UntilAsync(large.Name, s => s.Download is { Done: > 1_000_000 });
        Assert.True(running.Download is { Waiting: false, Error: null } && running.Download.Total == large.Bytes);
        Assert.True((await Of(second.Name)).Download is { Waiting: true, Done: 0 });
        await Assert.ThrowsAsync<IOException>(() => brain.MoveAsync(Path.Combine(rig.DataPath, "elsewhere"), _ => { })); // not while something is written to the folder

        await brain.StopDownloadAsync(second.Name);
        Assert.Null((await Of(second.Name)).Download);
        await brain.StopDownloadAsync(large.Name);
        var part = await Of(large.Name);
        Assert.True(part is { Download: null, Complete: false, Bytes: > 1_000_000 });
        await brain.DownloadAsync(large.Name);
        var more = await UntilAsync(large.Name, s => s.Download is { Waiting: false, Done: > 0 });
        Assert.True(more.Download!.Done >= part.Bytes, $"{more.Download.Done} after {part.Bytes}: it began anew.");
        await brain.StopDownloadAsync(large.Name);

        var gone = new ModelInfo("hf.co/mradermacher/TinyStories-656K-GGUF:Q9", "Gone", "", 1000, Repo, "TinyStories-656K.Q9.gguf", 512, 512);
        brain.Add(gone);
        await brain.DownloadAsync(gone.Name);
        var failed = await UntilAsync(gone.Name, s => s.Download is { Error: not null });
        output.WriteLine(failed.Download!.Error);
        Assert.True(failed is { Complete: false, Bytes: 0 });
        Assert.True(await brain.DeleteAsync(gone.Name)); // and what comes after it is not held up
        var small = ModelCatalogue.All.Single(m => m.Title == "Story toy");
        await brain.DownloadAsync(small.Name);
        await UntilAsync(small.Name, s => s is { Complete: true, Download: null });
    }

    /// <summary>Another program asks for a model by its name on Hugging Face, as it would ask Ollama.</summary>
    [Fact]
    public async Task Another_program_can_pull_from_Hugging_Face()
    {
        await using var rig = await ServerRig.StartAsync(Device);
        await using var api = await ApiTests.StartAsync(rig, ApiTests.FreePort());
        using var client = new HttpClient { BaseAddress = new Uri(api.State.Address!) };
        if (OllamaFactAttribute.Program is { Length: > 0 } ollama)
        {
            using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(ollama, $"pull {Name}") { RedirectStandardError = true, RedirectStandardOutput = true, Environment = { ["OLLAMA_HOST"] = client.BaseAddress.Authority, ["USERPROFILE"] = rig.DataPath } })!;
            var said = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(60));
            Assert.True(process.ExitCode == 0, await said);
        }
        else Assert.Contains("success", await (await client.PostAsync("/api/pull", Json(new { model = Name }))).Content.ReadAsStringAsync());
        Assert.Contains(Name, await client.GetStringAsync("/api/tags"));
        Assert.True((await AnswerAsync(client, "/api/chat", Name)).Length > 20);
        // The window shows it too, with what the file says about its chats.
        Assert.True((await rig.Brain.StateAsync()).Models.Single(m => m.Name == Name) is { Complete: true, Chat: 512, Other: { CachePerToken: 512, LongestChat: 512, Title: "TinyStories-656K Q8_0" } });
        Assert.Contains("\"cachePerToken\":512", File.ReadAllText(Path.Combine(rig.DataPath, "models.json")));
        using (var remove = await client.SendAsync(new HttpRequestMessage(HttpMethod.Delete, "/api/delete") { Content = Json(new { model = Name }) })) Assert.Equal(HttpStatusCode.OK, remove.StatusCode);
        Assert.DoesNotContain((await rig.Brain.StateAsync()).Models, m => m.Name == Name);
    }
}
