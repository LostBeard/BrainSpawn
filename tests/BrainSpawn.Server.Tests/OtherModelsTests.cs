using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using BrainSpawn.Brain;
using SpawnDev.AI.Server;
using Xunit.Abstractions;

namespace BrainSpawn.Server.Tests;

/// <summary>Models that other programs have downloaded, with the real 1 MB model in folders laid out like theirs.</summary>
public sealed class OtherModelsTests(ITestOutputHelper output) : IAsyncLifetime
{
    const string Toy = "tinystories:260k", Theirs = "hf.co/some-one/Stories-GGUF:Q8_0";
    static readonly string? Device = Environment.GetEnvironmentVariable("BRAINSPAWN_DEVICE") is { Length: > 0 } name ? name : null;
    readonly string _place = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "brainspawn-others-" + Guid.NewGuid().ToString("N"))).FullName;
    string _toy = "";

    public async Task InitializeAsync()
    {
        await using var rig = await ServerRig.StartAsync("cpu");
        using var window = await rig.WindowAsync();
        await AnswerAsync(window, "/brain/ai/api/chat", Toy); // which downloads it
        File.Copy(Directory.GetFiles(rig.Brain.Folder).Single(f => new FileInfo(f).Length == ModelCatalogue.Find(Toy)!.Bytes), _toy = Path.Combine(_place, "toy"));
    }

    public Task DisposeAsync() { Directory.Delete(_place, recursive: true); return Task.CompletedTask; }

    static Task<HttpResponseMessage> AskAsync(HttpClient client, string path, object body, string method = "POST") => client.SendAsync(new(new(method), path)
    {
        Headers = { { "Origin", client.BaseAddress!.GetLeftPart(UriPartial.Authority) } },
        Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
    });

    static object Question(string model) => new { model, stream = false, messages = new[] { new { role = "user", content = "Tell me about a dog" } }, options = new { num_predict = 20, temperature = 0 } };

    static async Task<string> AnswerAsync(HttpClient client, string path, string model)
    {
        using var response = await AskAsync(client, path, Question(model));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("message").GetProperty("content").GetString()!;
    }

    static async Task<List<ModelState>> StatesAsync(HttpClient window) => (await window.GetFromJsonAsync("/brain/models", BrainJson.Default.BrainState))!.Models;

    /// <summary>The library may answer from the clock tick before.</summary>
    static async Task SoonAsync(Func<Task<bool>> done)
    {
        for (var i = 0; i < 10 && !await done(); i++) await Task.Delay(50);
        Assert.True(await done());
    }

    string Put(string file, params string[] folders)
    {
        var to = Path.Combine([_place, .. folders, file]);
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        File.Copy(_toy, to);
        return to;
    }

    [Fact]
    public async Task A_model_of_another_program_answers_from_where_it_is_and_nobody_can_delete_it_here()
    {
        var file = Put("stories-Q8_0.gguf", "lms", "some-one", "Stories-GGUF");
        File.WriteAllText(Path.Combine(_place, "lms", "some-one", "Stories-GGUF", "broken-Q4_0.gguf"), "this is no model");
        HeaderOnly("nomic-bert", Path.Combine(_place, "lms", "some-one", "Stories-GGUF", "search-F16.gguf"));
        await using var rig = await ServerRig.StartAsync(Device, () => LocalModels.FindLmStudio(Path.Combine(_place, "lms")));
        using var window = await rig.WindowAsync();

        var ours = ModelCatalogue.Find(Toy)!;
        var theirs = Assert.Single(await StatesAsync(window), s => s.Other is not null);
        Assert.Equal((Theirs, ours.Bytes, true, true, false, ours.LongestChat, "LM Studio"), (theirs.Name, theirs.Bytes, theirs.Complete, theirs.Fits, theirs.TooLarge, theirs.Chat, theirs.Owner));
        Assert.Equal((Theirs, "some-one/Stories-GGUF:Q8_0", ours.CachePerToken, ours.LongestChat), (theirs.Other!.Name, theirs.Other.Title, theirs.Other.CachePerToken, theirs.Other.LongestChat)); // read from its header
        lock (rig.Log)
        {
            Assert.Single(rig.Log, l => l.Contains("broken-Q4_0.gguf") && l.Contains("cannot be used"));
            Assert.DoesNotContain(rig.Log, l => l.Contains("search-F16"));
        }

        var answer = await AnswerAsync(window, "/brain/ai/api/chat", Theirs);
        Assert.True(answer.Length > 20, answer);
        Assert.Empty(Directory.GetFiles(rig.Brain.Folder)); // nothing was copied or downloaded
        Assert.Equal(answer, await AnswerAsync(window, "/brain/ai/api/chat", Toy)); // our own download of the same file

        using var programs = await ApiAsync(rig);
        Assert.Equal(answer, await AnswerAsync(programs.Client, "/api/chat", Theirs));
        async Task<string[]> Names() => [.. (await programs.Client.GetFromJsonAsync<JsonElement>("/api/tags")).GetProperty("models").EnumerateArray().Select(m => m.GetProperty("name").GetString()!)];
        Assert.Contains(Theirs, await Names());
        Assert.Single(await Names(), n => n.StartsWith("hf.co/some-one/")); // the broken one and the one for a search would only fail
        using (var delete = await AskAsync(programs.Client, "/api/delete", new { model = Theirs }, "DELETE"))
        {
            Assert.Equal(HttpStatusCode.Forbidden, delete.StatusCode);
            Assert.Contains("belongs to another program", await delete.Content.ReadAsStringAsync());
        }
        Assert.Equal(HttpStatusCode.NotFound, (await AskAsync(window, "/brain/models?name=" + Uri.EscapeDataString(Theirs), new { }, "DELETE")).StatusCode);
        Assert.Equal(File.ReadAllBytes(_toy), File.ReadAllBytes(file));

        rig.Brain.UseOthers = false; // counts at once
        Assert.DoesNotContain(await StatesAsync(window), s => s.Owner is not null);
        await SoonAsync(async () => !(await Names()).Contains(Theirs));
        Assert.Equal(HttpStatusCode.NotFound, (await AskAsync(programs.Client, "/api/chat", Question(Theirs))).StatusCode);
        rig.Brain.UseOthers = true;
        await SoonAsync(async () => (await Names()).Contains(Theirs));
    }

    /// <summary>A GGUF file that says what kind of model it is, and nothing else.</summary>
    static void HeaderOnly(string kind, string path)
    {
        using var file = new BinaryWriter(File.Create(path));
        void Text(string text) { file.Write((ulong)text.Length); file.Write(Encoding.ASCII.GetBytes(text)); }
        file.Write("GGUF"u8); file.Write(3u); file.Write(0ul); file.Write(1ul); // version 3, no tensors, one entry
        Text("general.architecture"); file.Write(8u); Text(kind);
    }

    /// <summary>The app reads the start of every file that other programs have downloaded, whoever made it, each time it starts.</summary>
    [Fact]
    public async Task A_malicious_file_is_left_out_and_the_others_answer()
    {
        var folder = Path.GetDirectoryName(Put("stories-Q8_0.gguf", "lms", "some-one", "Stories-GGUF"))!;
        void Write(string name, Action<BinaryWriter> rest)
        {
            using var file = new BinaryWriter(File.Create(Path.Combine(folder, name)));
            file.Write("GGUF"u8); file.Write(3u); file.Write(0ul); file.Write(1ul); file.Write(4ul); file.Write("list"u8); file.Write(9u); // one entry, and that is an array
            rest(file);
        }
        Write("nested-Q4_0.gguf", file => { for (var i = 0; i < 200_000; i++) { file.Write(9u); file.Write(1ul); } file.Write(4u); file.Write(0ul); }); // of an array, of an array
        Write("endless-Q6_K.gguf", file => { file.Write(4u); file.Write(1ul << 60); }); // of more numbers than there is memory
        await using var rig = await ServerRig.StartAsync(Device, () => LocalModels.FindLmStudio(Path.Combine(_place, "lms")));
        using var window = await rig.WindowAsync();
        Assert.Equal(Theirs, Assert.Single(await StatesAsync(window), s => s.Other is not null).Name);
        lock (rig.Log) foreach (var name in new[] { "nested-Q4_0", "endless-Q6_K" }) output.WriteLine(Assert.Single(rig.Log, l => l.Contains(name) && l.Contains("cannot be used")));
        Assert.True((await AnswerAsync(window, "/brain/ai/api/chat", Theirs)).Length > 20);
    }

    [Fact]
    public async Task A_kind_of_model_the_engine_does_not_know_is_an_error_and_the_next_one_answers()
    {
        var folder = Path.GetDirectoryName(Put("stories-Q8_0.gguf", "lms", "some-one", "Stories-GGUF"))!;
        HeaderOnly("novel", Path.Combine(folder, "novel-Q4_0.gguf"));
        await using var rig = await ServerRig.StartAsync(Device, () => LocalModels.FindLmStudio(Path.Combine(_place, "lms")));
        using var window = await rig.WindowAsync();
        using (var failed = await AskAsync(window, "/brain/ai/api/chat", Question("hf.co/some-one/Stories-GGUF:Q4_0")))
        {
            var said = await failed.Content.ReadAsStringAsync();
            output.WriteLine($"{(int)failed.StatusCode} {said}");
            Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
            Assert.False(string.IsNullOrWhiteSpace(JsonDocument.Parse(said).RootElement.GetProperty("error").GetString()));
        }
        Assert.True((await AnswerAsync(window, "/brain/ai/api/chat", Theirs)).Length > 20);
        File.Delete(Path.Combine(folder, "novel-Q4_0.gguf")); // it is not held open
    }

    [Fact]
    public async Task One_of_our_models_that_another_program_has_is_not_downloaded_again()
    {
        var file = Put("sha256-1", "blobs");
        await using var rig = await ServerRig.StartAsync(Device, () => File.Exists(file) ? [new LocalModel("TinyStories:260k", file, new FileInfo(file).Length, File.GetLastWriteTimeUtc(file), "Ollama")] : []);
        using var window = await rig.WindowAsync();
        ModelState Of(List<ModelState> states) => Assert.Single(states, s => s.Name.Equals(Toy, StringComparison.OrdinalIgnoreCase));

        var there = Of(await StatesAsync(window));
        Assert.Equal((Toy, true, "Ollama", null), (there.Name, there.Complete, there.Owner, there.Other));
        Assert.True((await AnswerAsync(window, "/brain/ai/api/chat", Toy)).Length > 20);
        Assert.Empty(Directory.GetFiles(rig.Brain.Folder));

        File.Delete(file); // Ollama removes it, although it is loaded here
        rig.Brain.UseOthers = true; // looks again now, not in a few seconds
        Assert.Equal((Toy, false, 0, null), (Of(await StatesAsync(window)).Name, Of(await StatesAsync(window)).Complete, Of(await StatesAsync(window)).Bytes, Of(await StatesAsync(window)).Owner));
    }

    sealed record Programs(ApiHost Host, HttpClient Client) : IDisposable
    {
        public void Dispose() { Client.Dispose(); Host.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
    }

    static async Task<Programs> ApiAsync(ServerRig rig)
    {
        using (var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0))
        {
            probe.Start();
            rig.Data.Change(s => s.ApiPort = ((IPEndPoint)probe.LocalEndpoint).Port);
        }
        var api = new ApiHost(rig.Brain, rig.Data, _ => { });
        await api.ApplyAsync();
        return new(api, new() { BaseAddress = new(api.State.Address!) });
    }
}
