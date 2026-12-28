using System.ClientModel;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using BrainSpawn.Brain;
using OpenAI;
using OpenAI.Chat;
using Xunit.Abstractions;

namespace BrainSpawn.Server.Tests;

/// <summary>Runs only with the path of Ollama's own program in BRAINSPAWN_OLLAMA.</summary>
public sealed class OllamaFactAttribute : FactAttribute
{
    public static string? Program => Environment.GetEnvironmentVariable("BRAINSPAWN_OLLAMA");
    public OllamaFactAttribute() { if (Program is not { Length: > 0 }) Skip = "Needs Ollama's program: set BRAINSPAWN_OLLAMA to the path of ollama.exe"; }
}

/// <summary>The listener for other programs, with a real 1 MB model, and the programs themselves where there are any.</summary>
public sealed class ApiTests(ITestOutputHelper output)
{
    const string Toy = "tinystories:260k";
    static readonly string? Device = Environment.GetEnvironmentVariable("BRAINSPAWN_DEVICE") is { Length: > 0 } name ? name : null;

    internal static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    static StringContent Json(object value) => new(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json");

    internal static async Task<ApiHost> StartAsync(ServerRig rig, int port)
    {
        rig.Data.Change(s => s.ApiPort = port);
        var api = new ApiHost(rig.Brain, rig.Data, line => { lock (rig.Log) rig.Log.Add(line); }) { Again = TimeSpan.FromMilliseconds(300) };
        await api.ApplyAsync();
        return api;
    }

    static async Task UntilAsync(Func<bool> done, string what)
    {
        for (var clock = Stopwatch.StartNew(); !done(); await Task.Delay(50)) Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), what);
    }

    [Fact]
    public async Task Websites_are_refused_and_only_the_known_routes_exist()
    {
        await using var rig = await ServerRig.StartAsync(Device);
        await using var api = await StartAsync(rig, FreePort());
        Assert.Null(api.State.Problem);
        using var client = new HttpClient { BaseAddress = new Uri(api.State.Address!) };
        async Task<HttpResponseMessage> Send(string method, string path, params (string Name, string Value)[] headers)
        {
            using var request = new HttpRequestMessage(new HttpMethod(method), path);
            foreach (var (name, value) in headers) request.Headers.TryAddWithoutValidation(name, value);
            if (method is "POST" or "DELETE") request.Content = new StringContent(JsonSerializer.Serialize(new { model = Toy }), Encoding.UTF8, "text/plain"); // what a page may send without asking first
            var answer = await client.SendAsync(request);
            if (answer.StatusCode == HttpStatusCode.InternalServerError) output.WriteLine($"{method} {path}: {await answer.Content.ReadAsStringAsync()}");
            return answer;
        }
        Assert.Equal(HttpStatusCode.OK, (await Send("GET", "/api/version")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"http://localhost:{api.State.Port}/api/version")).StatusCode);
        if (Socket.OSSupportsIPv6) Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"http://[::1]:{api.State.Port}/api/version")).StatusCode);
        Assert.StartsWith("Ollama is running", await client.GetStringAsync("/"));
        lock (rig.Log) Assert.DoesNotContain(rig.Log, line => line.StartsWith("the engine runs on", StringComparison.Ordinal)); // looking whether anyone is there wakes no graphics chip

        foreach (var origin in new[] { "https://example.org", "null", "http://localhost.example.org", "file://" })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await Send("POST", "/api/pull", ("Origin", origin))).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await Send("OPTIONS", "/api/pull", ("Origin", origin))).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await Send("GET", "/api/tags", ("Origin", origin))).StatusCode);
        }
        Assert.Equal(HttpStatusCode.MisdirectedRequest, (await Send("GET", "/api/tags", ("Host", "example.org"))).StatusCode); // a page that points its own name here
        Assert.False(Directory.EnumerateFiles(Path.Combine(rig.DataPath, "models")).Any(), "A website started a download.");

        var local = await Send("GET", "/api/tags", ("Origin", "http://localhost:3000"));
        Assert.Equal((HttpStatusCode.OK, "http://localhost:3000"), (local.StatusCode, local.Headers.GetValues("Access-Control-Allow-Origin").Single()));
        var asked = await Send("OPTIONS", "/api/chat", ("Origin", "http://localhost:3000"), ("Access-Control-Request-Headers", "content-type,authorization"));
        Assert.Equal((HttpStatusCode.NoContent, "content-type,authorization"), (asked.StatusCode, asked.Headers.GetValues("Access-Control-Allow-Headers").Single()));

        foreach (var path in new[] { "/brain/models", "/brain/desktop", "/brain/ai/api/tags", "/ai/hive/state", "/ai/progress", "/mcp", "/index.html" })
            Assert.Equal(HttpStatusCode.NotFound, (await Send("GET", path)).StatusCode);
    }

    [Fact]
    public async Task OpenAIs_own_library_finds_a_pulled_model_and_chats()
    {
        await using var rig = await ServerRig.StartAsync(Device);
        await using var api = await StartAsync(rig, FreePort());
        using var client = new HttpClient { BaseAddress = new Uri(api.State.Address!) };
        var openai = new OpenAIClient(new ApiKeyCredential("anything"), new OpenAIClientOptions { Endpoint = new Uri(api.State.Address + "/v1") });
        Assert.Empty((await openai.GetOpenAIModelClient().GetModelsAsync()).Value);
        var missing = await Assert.ThrowsAsync<ClientResultException>(() => openai.GetChatClient(Toy).CompleteChatAsync("Hello"));
        Assert.Equal(404, missing.Status);

        var pull = await (await client.PostAsync("/api/pull", Json(new { model = Toy }))).Content.ReadAsStringAsync();
        Assert.EndsWith("{\"status\":\"success\"}\n", pull);
        Assert.Equal(Toy, Assert.Single((await openai.GetOpenAIModelClient().GetModelsAsync()).Value).Id);
        var options = new ChatCompletionOptions { MaxOutputTokenCount = 40, Temperature = 0 };
        ChatMessage[] messages = [new UserChatMessage("Tell me about a dog")];
        var whole = (await openai.GetChatClient(Toy).CompleteChatAsync(messages, options)).Value;
        output.WriteLine($"{whole.Usage.OutputTokenCount} tokens, {whole.FinishReason}: {whole.Content[0].Text}");
        Assert.Equal((ChatFinishReason.Length, 40), (whole.FinishReason, whole.Usage.OutputTokenCount));
        var (streamed, pieces) = ("", 0);
        await foreach (var update in openai.GetChatClient(Toy).CompleteChatStreamingAsync(messages, options))
            foreach (var part in update.ContentUpdate) { streamed += part.Text; pieces++; }
        Assert.Equal(whole.Content[0].Text, streamed);
        Assert.True(pieces > 10, $"The answer came in {pieces} pieces.");
    }

    [Fact]
    public async Task A_taken_port_is_explained_and_used_once_it_is_free()
    {
        await using var rig = await ServerRig.StartAsync(Device);
        var other = new TcpListener(IPAddress.Any, 0); // every address, which Windows would let us share
        other.Start();
        var port = ((IPEndPoint)other.LocalEndpoint).Port;
        await using var api = await StartAsync(rig, port);
        Assert.Null(api.State.Address);
        Assert.StartsWith($"Another program is using port {port}.", api.State.Problem);

        rig.Data.Change(s => s.ApiPort = FreePort());
        await api.ApplyAsync();
        var elsewhere = api.State;
        Assert.Equal((null, $"http://127.0.0.1:{elsewhere.Port}"), (elsewhere.Problem, elsewhere.Address));

        rig.Data.Change(s => s.ApiPort = port);
        await api.ApplyAsync();
        Assert.NotNull(api.State.Problem);
        other.Stop();
        await UntilAsync(() => api.State is { Address: not null, Problem: null }, "The port is free, but it was not taken.");
        using var client = new HttpClient();
        Assert.Contains("version", await client.GetStringAsync(api.State.Address + "/api/version"));
        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetStringAsync(elsewhere.Address + "/api/version")); // it moved

        rig.Data.Change(s => s.Api = false);
        await api.ApplyAsync();
        Assert.Equivalent(new ApiState(false, port, null, null, false, [], []), api.State, strict: true);
        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetStringAsync($"http://127.0.0.1:{port}/api/version"));
    }

    [OllamaFact]
    public async Task Ollamas_own_program_works_with_it_and_a_running_Ollama_is_named()
    {
        await using var rig = await ServerRig.StartAsync(Device);
        var port = FreePort();
        Process Ollama(string arguments) => Process.Start(new ProcessStartInfo(OllamaFactAttribute.Program!, arguments)
        {
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
            Environment = { ["OLLAMA_HOST"] = $"127.0.0.1:{port}", ["OLLAMA_MODELS"] = Path.Combine(rig.DataPath, "ollama"), ["USERPROFILE"] = rig.DataPath },
        })!;
        async Task<string> RunAsync(string arguments)
        {
            var clock = Stopwatch.StartNew();
            using var process = Ollama(arguments);
            process.StandardInput.Close();
            var (text, errors) = (process.StandardOutput.ReadToEndAsync(), process.StandardError.ReadToEndAsync());
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(60));
            output.WriteLine($"ollama {arguments} -> {process.ExitCode} after {clock.ElapsedMilliseconds} ms: {await text}");
            Assert.True(process.ExitCode == 0, await errors);
            return await text;
        }

        using (var real = Ollama("serve"))
        {
            real.OutputDataReceived += (_, _) => { }; real.ErrorDataReceived += (_, _) => { };
            real.BeginOutputReadLine(); real.BeginErrorReadLine();
            using var client = new HttpClient();
            for (var clock = Stopwatch.StartNew(); ; await Task.Delay(100))
            {
                try { await client.GetStringAsync($"http://127.0.0.1:{port}/"); break; }
                catch (HttpRequestException) when (clock.Elapsed < TimeSpan.FromSeconds(20)) { }
            }
            var asked = Stopwatch.StartNew();
            await using var blocked = await StartAsync(rig, port);
            output.WriteLine($"after {asked.ElapsedMilliseconds} ms: {blocked.State.Problem} {string.Join(" / ", rig.Log)}");
            // When the computer is busy, Ollama may not say in time who it is. Then the app asks again.
            await UntilAsync(() => blocked.State.Problem?.StartsWith($"Ollama is running and uses port {port}.", StringComparison.Ordinal) == true, $"It says: {blocked.State.Problem}");
            real.Kill(entireProcessTree: true);
            await real.WaitForExitAsync();
            await UntilAsync(() => blocked.State.Address is not null, "Ollama has ended, but its port was not taken.");
        }
        await using var api = await StartAsync(rig, port);
        Assert.DoesNotContain(Toy, await RunAsync("list"));
        // It downloads the model and answers. The toy seldom stops by itself, so the user does: Ctrl+C when there is enough to read.
        using (var process = Ollama($"run {Toy} \"Tell me about a dog\""))
        {
            process.StandardInput.Close();
            _ = process.StandardError.ReadToEndAsync();
            var (text, piece) = ("", new char[16]);
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            while (text.Length <= 40)
            {
                var read = await process.StandardOutput.ReadAsync(piece, limit.Token);
                Assert.True(read > 0, $"It ended after \"{text}\".");
                text += new string(piece, 0, read);
            }
            process.Kill(entireProcessTree: true);
            output.WriteLine($"ollama run: {text}");
        }
        // Nobody waits for the rest (up to 2,000 tokens, most of a minute here), so the next question has its turn at once.
        using (var next = new HttpClient())
        {
            var clock = Stopwatch.StartNew();
            using var answer = await next.PostAsJsonAsync($"http://127.0.0.1:{port}/api/generate", new { model = Toy, prompt = "A cat", stream = false, options = new { num_predict = 5 } });
            output.WriteLine($"the next answer took {clock.ElapsedMilliseconds} ms");
            Assert.True(answer.IsSuccessStatusCode && clock.Elapsed < TimeSpan.FromSeconds(10), $"{answer.StatusCode} after {clock.Elapsed}: the model went on writing for nobody.");
        }
        Assert.Contains("ago", await RunAsync("list"));
        Assert.Contains("Forever", await RunAsync("ps"));
        Assert.Contains("deleted", await RunAsync($"rm {Toy}"));
    }
}
