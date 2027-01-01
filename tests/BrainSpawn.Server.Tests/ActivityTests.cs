using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BrainSpawn.Brain;
using Xunit.Abstractions;

namespace BrainSpawn.Server.Tests;

/// <summary>What the Activity page is told, with real requests to a real model.</summary>
public sealed class ActivityTests(ITestOutputHelper output)
{
    const string Toy = "tinystories:260k";
    static readonly string? Device = Environment.GetEnvironmentVariable("BRAINSPAWN_DEVICE") is { Length: > 0 } name ? name : null;

    static object Question(int most, bool stream = false) => new { model = Toy, stream, messages = new[] { new { role = "user", content = "Tell me about a secret dog" } }, options = new { num_predict = most, temperature = 0 } };

    [Fact]
    public async Task Who_asked_which_model_and_how_fast_it_was()
    {
        await using var rig = await ServerRig.StartAsync(Device);
        await using var api = await ApiTests.StartAsync(rig, ApiTests.FreePort());
        using var window = await rig.WindowAsync();
        window.DefaultRequestHeaders.Add("Origin", window.BaseAddress!.GetLeftPart(UriPartial.Authority)); // as a browser does
        // It hangs up at once. Otherwise .NET reads on for up to 2 seconds after a response is dropped, and the toy has written everything by then.
        using var program = new HttpClient(new SocketsHttpHandler { ResponseDrainTimeout = TimeSpan.Zero, MaxResponseDrainSize = 0 }) { BaseAddress = new Uri(api.State.Address!) };
        program.DefaultRequestHeaders.UserAgent.ParseAdd("ollama/0.40.25 (amd64 windows) Go/go1.24");
        async Task<ActivityState> Look() => (await window.GetFromJsonAsync("/brain/activity", BrainJson.Default.ActivityState))!;

        Assert.True(await Look() is { Chip: null, Loaded: [], Requests: [] }); // and looking did not start the engine
        await program.GetStringAsync("/api/tags"); // a list is nothing to write home about
        Assert.Empty((await Look()).Requests);

        Assert.Equal(HttpStatusCode.NotFound, (await program.PostAsJsonAsync("/api/chat", Question(20))).StatusCode); // not downloaded yet
        Assert.Equal(HttpStatusCode.OK, (await program.PostAsJsonAsync("/api/pull", new { model = Toy, stream = false })).StatusCode);
        var answer = await (await program.PostAsJsonAsync("/api/chat", Question(20))).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(HttpStatusCode.OK, (await window.PostAsJsonAsync("/brain/ai/api/chat", Question(20))).StatusCode);

        var state = await Look();
        foreach (var r in state.Requests) output.WriteLine(r.ToString());
        Assert.NotNull(state.Chip);
        Assert.Equal([("BrainSpawn", "/api/chat", "done"), ("ollama", "/api/chat", "done"), ("ollama", "/api/pull", "done"), ("ollama", "/api/chat", "failed")], state.Requests.Select(r => (r.From, r.Route, r.State)));
        Assert.All(state.Requests, r => Assert.Equal(Toy, r.Model));
        var first = state.Requests[1]; // the same numbers the program got
        Assert.Equal((answer.GetProperty("prompt_eval_count").GetInt32(), answer.GetProperty("eval_count").GetInt32()), (first.Read + first.Kept, first.Written));
        Assert.True(first is { Kept: 0, ReadSpeed: > 0, WriteSpeed: > 0, Seconds: > 0 }, first.ToString());
        Assert.True(state.Requests[0].Kept > 0, "The second time, the same question was read again from the start.");
        Assert.DoesNotContain("secret", await window.GetStringAsync("/brain/activity")); // numbers only
        var loaded = Assert.Single(state.Loaded);
        Assert.True(loaded.Name == Toy && loaded.Bytes > 0 && loaded.Chat > 0 && loaded.Bytes < state.Memory, loaded.ToString());

        // The first word comes when the program sees it, and not with the first line, which may be empty.
        var wait = System.Diagnostics.Stopwatch.StartNew();
        double? seen = null;
        using (var request = new HttpRequestMessage(HttpMethod.Post, "/api/chat") { Content = JsonContent.Create(Question(200, stream: true)) })
        using (var response = await program.SendAsync(request, HttpCompletionOption.ResponseHeadersRead))
        using (var reader = new StreamReader(await response.Content.ReadAsStreamAsync()))
            while (await reader.ReadLineAsync() is { } line)
                if (seen is null && JsonDocument.Parse(line).RootElement.TryGetProperty("message", out var said) && said.GetProperty("content").GetString() is { Length: > 0 }) seen = wait.Elapsed.TotalSeconds;
        var told = (await Look()).Requests[0];
        output.WriteLine($"first word: seen after {seen:0.000} s, told {told.First:0.000} s, all {told.Seconds:0.000} s");
        Assert.InRange(told.First!.Value, 0.0001, told.Seconds);
        Assert.InRange(Math.Abs(told.First.Value - seen!.Value), 0, 0.25);

        // One that somebody walks away from. The toy does not end by itself so soon.
        using (var request = new HttpRequestMessage(HttpMethod.Post, "/api/chat") { Content = JsonContent.Create(Question(1500, stream: true)) })
        using (var response = await program.SendAsync(request, HttpCompletionOption.ResponseHeadersRead))
        using (var reader = new StreamReader(await response.Content.ReadAsStreamAsync()))
        {
            await reader.ReadLineAsync();
            Assert.Equal("running", (await Look()).Requests[0].State);
            Assert.Equal(HttpStatusCode.Conflict, (await window.DeleteAsync("/brain/activity/loaded")).StatusCode);
        }
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while ((await Look()).Requests[0].State == "running" && clock.Elapsed.TotalSeconds < 20) await Task.Delay(100);
        output.WriteLine($"walked away: {(await Look()).Requests[0]}");
        Assert.Equal("stopped", (await Look()).Requests[0].State);

        Assert.Equal(HttpStatusCode.NoContent, (await window.DeleteAsync("/brain/activity/loaded")).StatusCode);
        Assert.Empty((await Look()).Loaded);
        Assert.Equal(HttpStatusCode.OK, (await program.PostAsJsonAsync("/api/chat", Question(5))).StatusCode); // and it comes back by itself
        Assert.Single((await Look()).Loaded);
        Assert.Equal(HttpStatusCode.NotFound, (await program.GetAsync("/brain/activity")).StatusCode); // only for the window
    }

    /// <summary>The page has a model loaded while the user still writes. The question then reads only its own words.</summary>
    [Fact]
    public async Task What_is_loaded_ahead_makes_the_first_question_short()
    {
        await using var rig = await ServerRig.StartAsync(Device);
        using var window = await rig.WindowAsync();
        window.DefaultRequestHeaders.Add("Origin", window.BaseAddress!.GetLeftPart(UriPartial.Authority));
        async Task<ActivityState> Look() => (await window.GetFromJsonAsync("/brain/activity", BrainJson.Default.ActivityState))!;
        async Task<string?> Warm(string model, string? system)
        {
            using var answer = await window.PostAsync("/brain/ai/api/warm", new StringContent(OllamaWords.Warm(model, system, null, false), System.Text.Encoding.UTF8, "application/json"));
            Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
            return OllamaWords.WarmFailed(await answer.Content.ReadAsStringAsync());
        }
        Assert.NotNull(await Warm("nobody:1b", null)); // and the page is told

        Assert.True(await rig.Brain.DownloadAsync(Toy));
        for (var i = 0; !(await rig.Brain.StateAsync()).Models.Single(m => m.Name == Toy).Complete; i++)
        {
            Assert.True(i < 1200, "The toy was not downloaded within a minute.");
            await Task.Delay(50);
        }
        const string Told = "You tell short stories about animals. They live on a farm near a small lake, and they are always kind to each other.";
        Assert.Null(await Warm(Toy, Told));
        var state = await Look();
        Assert.Equal(Toy, Assert.Single(state.Loaded).Name);
        Assert.DoesNotContain(state.Requests, r => r.Model == Toy); // nobody has asked anything yet

        var question = OllamaWords.Question(Toy, [new("system", Told), new("user", "Hi")], new() { MaxOutputTokens = 5 }, false, null);
        Assert.Equal(HttpStatusCode.OK, (await window.PostAsync("/brain/ai/api/chat", new StringContent(question, System.Text.Encoding.UTF8, "application/json"))).StatusCode);
        var first = (await Look()).Requests[0];
        output.WriteLine(first.ToString());
        Assert.True(first.Kept > first.Read, first.ToString());
    }

    [Fact]
    public async Task Only_the_last_hundred_are_kept()
    {
        await using var rig = await ServerRig.StartAsync(Device);
        await using var api = await ApiTests.StartAsync(rig, ApiTests.FreePort());
        using var program = new HttpClient { BaseAddress = new Uri(api.State.Address!) };
        for (var i = 0; i < 105; i++) await program.PostAsJsonAsync("/api/chat", new { model = $"none-{i}" });
        var requests = rig.Brain.Activity.Requests;
        Assert.Equal((100, "none-104", "none-5", "A program"), (requests.Count, requests[0].Model, requests[^1].Model, requests[0].From));
    }
}
