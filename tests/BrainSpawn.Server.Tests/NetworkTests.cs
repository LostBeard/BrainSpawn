using System.ClientModel;
using System.ClientModel.Primitives;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using BrainSpawn.Brain;
using OpenAI;
using Xunit.Abstractions;

namespace BrainSpawn.Server.Tests;

/// <summary>Runs only where Windows' firewall may ask about a program that listens on the network: with BRAINSPAWN_TEST_NETWORK=1.</summary>
public sealed class NetworkFactAttribute : FactAttribute
{
    public NetworkFactAttribute() { if (Environment.GetEnvironmentVariable("BRAINSPAWN_TEST_NETWORK") != "1") Skip = "Listens on the real network, where a firewall may ask: set BRAINSPAWN_TEST_NETWORK=1"; }
}

/// <summary>
/// Other devices in the network. Here one comes from 127.0.0.2, a second address that every computer has for itself: for the server it is not "this machine",
/// and no firewall asks about it.
/// </summary>
public sealed class NetworkTests(ITestOutputHelper output)
{
    const string Toy = "tinystories:260k", OtherDevice = "127.0.0.2";
    static readonly string? Device = Environment.GetEnvironmentVariable("BRAINSPAWN_DEVICE") is { Length: > 0 } name ? name : null;

    internal static HttpClient From(string address, string server) => new(new SocketsHttpHandler
    {
        ConnectCallback = async (context, stop) =>
        {
            var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                socket.Bind(new IPEndPoint(IPAddress.Parse(address), 0));
                await socket.ConnectAsync(context.DnsEndPoint, stop);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch { socket.Dispose(); throw; }
        },
    }) { BaseAddress = new Uri(server) };

    static StringContent Json(object value) => new(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json");

    static async Task<(HttpStatusCode Status, string Body)> AskAsync(HttpClient client, HttpMethod method, string path, object? body = null, string? key = null, string header = "Authorization")
    {
        using var request = new HttpRequestMessage(method, path) { Content = body is null ? null : Json(body) };
        if (key is not null) request.Headers.Add(header, header == "Authorization" ? "Bearer " + key : key);
        using var response = await client.SendAsync(request);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    static async Task<ApiHost> StartAsync(ServerRig rig, string network)
    {
        Environment.SetEnvironmentVariable("BRAINSPAWN_NETWORK", network);
        return await ApiTests.StartAsync(rig, ApiTests.FreePort());
    }

    [Fact]
    public async Task Another_device_needs_a_key_and_can_use_the_models_but_not_change_them()
    {
        await using var rig = await ServerRig.StartAsync(Device);
        await using var api = await StartAsync(rig, OtherDevice);
        using var here = new HttpClient { BaseAddress = new Uri(api.State.Address!) };
        using var phone = From(OtherDevice, $"http://{OtherDevice}:{api.State.Port}");
        await Assert.ThrowsAsync<HttpRequestException>(() => phone.GetStringAsync("/")); // off as long as nobody turns it on
        Assert.True(api.State is { Network: false, Addresses: [] });

        rig.Data.Change(s => s.ApiNetwork = true);
        await api.ApplyAsync();
        Assert.Equal([$"http://{OtherDevice}:{api.State.Port}"], api.State.Addresses);
        Assert.Contains("success", (await AskAsync(here, HttpMethod.Post, "/api/pull", new { model = Toy })).Body); // this machine needs no key, as before
        var chat = new { model = Toy, stream = false, max_tokens = 12, options = new { num_predict = 12 }, messages = new[] { new { role = "user", content = "Tell me about a dog" } } };

        // Nothing is said to a stranger, and each protocol's programs understand why.
        foreach (var path in new[] { "/", "/api/tags", "/api/version", "/api/pull", "/v1/models", "/brain/models", "/nothing" })
            foreach (var key in new[] { null, "", "anything", "bs-" + new string('A', 43) })
                Assert.Equal((path, key, HttpStatusCode.Unauthorized), (path, key, (await AskAsync(phone, HttpMethod.Get, path, key: key)).Status));
        var refused = (await AskAsync(phone, HttpMethod.Post, "/api/chat", chat)).Body;
        output.WriteLine(refused);
        Assert.Contains("needs a key", JsonDocument.Parse(refused).RootElement.GetProperty("error").GetString());
        Assert.Contains("needs a key", JsonDocument.Parse((await AskAsync(phone, HttpMethod.Post, "/v1/chat/completions", chat)).Body).RootElement.GetProperty("error").GetProperty("message").GetString());
        Assert.Equal("authentication_error", JsonDocument.Parse((await AskAsync(phone, HttpMethod.Post, "/v1/messages", chat)).Body).RootElement.GetProperty("error").GetProperty("type").GetString());

        var (mine, second) = (api.Keys.Add("  Phone "), api.Keys.Add("Tablet"));
        Assert.Equal(["Phone", "Tablet"], api.State.Keys.Select(k => k.Name));
        Assert.Contains(Toy, (await AskAsync(phone, HttpMethod.Get, "/api/tags", key: mine)).Body);
        Assert.Contains("\"done\":true", (await AskAsync(phone, HttpMethod.Post, "/api/chat", chat, mine)).Body);
        var anthropic = await AskAsync(phone, HttpMethod.Post, "/v1/messages", chat, second, "x-api-key");
        Assert.True(anthropic.Status == HttpStatusCode.OK, anthropic.Body);
        Assert.Equal(["Tablet", "Phone"], rig.Brain.Activity.Requests.Take(2).Select(r => r.From)); // and nobody who was turned away
        foreach (var (method, path) in new[] { (HttpMethod.Post, "/api/pull"), (HttpMethod.Delete, "/api/delete"), (HttpMethod.Post, "/api/pull/") })
            Assert.Equal((path, HttpStatusCode.Forbidden), (path, (await AskAsync(phone, method, path, new { model = Toy }, mine)).Status));
        Assert.Equal(HttpStatusCode.NotFound, (await AskAsync(phone, HttpMethod.Get, "/brain/models", key: mine)).Status);
        Assert.Contains(Toy, (await AskAsync(here, HttpMethod.Get, "/api/tags")).Body); // still there

        // The file knows how to recognise a key, but not the key. After a restart it still opens.
        var saved = File.ReadAllText(Path.Combine(rig.DataPath, "settings.json"));
        Assert.DoesNotContain(mine[10..], saved);
        Assert.NotNull(new ApiKeys(new DataFolder(rig.DataPath)).NameOf(mine));

        Assert.True(api.Keys.Remove(api.State.Keys[0].Start));
        Assert.False(api.Keys.Remove("bs-nothing"));
        Assert.Equal(HttpStatusCode.Unauthorized, (await AskAsync(phone, HttpMethod.Get, "/api/tags", key: mine)).Status);
        Assert.Equal(HttpStatusCode.OK, (await AskAsync(phone, HttpMethod.Get, "/api/tags", key: second)).Status);
        rig.Data.Change(s => s.ApiNetwork = false);
        await api.ApplyAsync();
        await Assert.ThrowsAsync<HttpRequestException>(() => phone.GetStringAsync("/"));
        Assert.Equal(HttpStatusCode.OK, (await AskAsync(here, HttpMethod.Get, "/api/tags")).Status);
    }

    /// <summary>A day, a week from Monday on, and a month, in the user's calendar. Each day is kept, so that another time can be chosen later.</summary>
    [Fact]
    public async Task What_a_key_has_used_is_counted_for_the_day_the_week_and_the_month()
    {
        await using var rig = await ServerRig.StartAsync(Device);
        var today = new DateOnly(2027, 1, 30); // a Saturday
        ApiKeys Keys() => new(rig.Data) { Today = () => today };
        var keys = Keys();
        var start = keys.Add("Phone")[..9];
        long Used(string per) { Assert.True(keys.SetLimit(start, 100, per)); return keys.UsedBy(keys.All[0]); }
        keys.Count(start, 60);
        today = today.AddDays(1);
        keys.Count(start, 30);
        keys.Count(start, 0);
        keys.Count("bs-nobody", 1000);
        Assert.Equal((30, 90, 90), (Used("day"), Used("week"), Used("month")));
        today = today.AddDays(1); // Monday, and the first of February
        keys = Keys(); // as after a restart
        keys.Count(start, 5);
        Assert.Equal((5, 5, 5), (Used("day"), Used("week"), Used("month")));
        today = today.AddDays(1);
        keys.Count(start, 95);
        Assert.Equal((95, 100, 100), (Used("day"), Used("week"), Used("month")));
        Assert.Contains("100 tokens for this month", keys.WhyNot(keys.All[0]));
        Assert.Equal(95, Used("day"));
        Assert.Null(keys.WhyNot(keys.All[0]));
        Assert.True(keys.SetLimit(start, 0, "day"));
        Assert.Equal((0L, null), (keys.All[0].Limit, keys.All[0].Per));
        Assert.False(keys.SetLimit("bs-nobody", 5, "day"));
        Assert.Throws<ArgumentException>(() => keys.SetLimit(start, 5, "year"));
        Assert.True(keys.Remove(start));
        Assert.DoesNotContain(start, File.ReadAllText(Path.Combine(rig.DataPath, "key-usage.json")));
        File.WriteAllText(Path.Combine(rig.DataPath, "key-usage.json"), "{ not json"); // damaged: it counts from nothing, and the keys still work
        keys = Keys();
        start = keys.Add("Tablet")[..9];
        keys.Count(start, 7);
        Assert.Equal(7, keys.UsedBy(keys.All[0]));
    }

    [Fact]
    public async Task A_device_that_has_used_its_tokens_is_told_so_and_the_others_go_on()
    {
        await using var rig = await ServerRig.StartAsync(Device);
        rig.Data.Change(s => s.ApiNetwork = true);
        await using var api = await StartAsync(rig, OtherDevice);
        using var here = new HttpClient { BaseAddress = new Uri(api.State.Address!) };
        using var phone = From(OtherDevice, api.State.Addresses[0]);
        Assert.Contains("success", (await AskAsync(here, HttpMethod.Post, "/api/pull", new { model = Toy })).Body);
        var chat = new { model = Toy, stream = false, max_tokens = 12, options = new { num_predict = 12 }, messages = new[] { new { role = "user", content = "Tell me about a dog" } } };
        var (mine, second) = (api.Keys.Add("Phone"), api.Keys.Add("Tablet"));
        Assert.True(api.Keys.SetLimit(mine[..9], 5, "week"));
        Assert.Equal(HttpStatusCode.OK, (await AskAsync(phone, HttpMethod.Post, "/api/chat", chat, mine)).Status); // it goes over the limit, and is finished
        var request = rig.Brain.Activity.Requests[0];
        output.WriteLine($"read {request.Read}, written {request.Written}");
        Assert.Equal((request.Read + request.Written, 5, "week"), (api.State.Keys[0].Used, api.State.Keys[0].Limit, api.State.Keys[0].Per));
        Assert.True(request.Read + request.Written >= 5);

        foreach (var path in new[] { "/api/chat", "/api/chat/", "/api/generate", "/v1/chat/completions", "/v1/responses", "/v1/completions", "/v1/messages" })
        {
            var refused = await AskAsync(phone, HttpMethod.Post, path, chat, mine);
            Assert.Equal((path, HttpStatusCode.TooManyRequests), (path, refused.Status));
            Assert.Contains("has used its 5 tokens for this week. It can continue on Monday", refused.Body.Replace("\\u0027", "'"));
        }
        Assert.Equal("rate_limit_error", JsonDocument.Parse((await AskAsync(phone, HttpMethod.Post, "/v1/messages", chat, mine)).Body).RootElement.GetProperty("error").GetProperty("type").GetString());
        Assert.Equal(HttpStatusCode.OK, (await AskAsync(phone, HttpMethod.Get, "/api/tags", key: mine)).Status); // that costs nothing
        Assert.Equal(HttpStatusCode.OK, (await AskAsync(phone, HttpMethod.Post, "/v1/chat/completions", chat, second)).Status);
        Assert.Equal(HttpStatusCode.OK, (await AskAsync(here, HttpMethod.Post, "/api/chat", chat)).Status);
        Assert.Equal(request.Read + request.Written, api.State.Keys[0].Used); // neither what was refused nor what others asked
        Assert.True(api.State.Keys[1].Used > 0);
        Assert.True(api.Keys.SetLimit(mine[..9], 1_000_000, "week"));
        Assert.Equal(HttpStatusCode.OK, (await AskAsync(phone, HttpMethod.Post, "/api/chat", chat, mine)).Status);
    }

    /// <summary>With a real model: the toy has written everything before anybody can stop it.</summary>
    [ModelsFact(Skip = "The engine does not report an answer that was stopped (seen 2027-01-02). Waits for a version of SpawnDev.AI.Server that does.")]
    public async Task What_a_model_has_written_counts_also_when_the_device_does_not_wait_for_the_end()
    {
        const string model = "qwen3:0.6b-q8_0";
        var folder = Directory.CreateTempSubdirectory("brainspawn-limit-").FullName;
        try
        {
            void Log(string line) { try { output.WriteLine(line); } catch (InvalidOperationException) { } } // the test is over
            await using var brain = new NativeBrain(ModelsFactAttribute.Folder!, Log, Device, () => []) { LongestChat = 4096 };
            var data = new DataFolder(folder);
            data.Change(s => (s.ApiPort, s.ApiNetwork) = (ApiTests.FreePort(), true));
            Environment.SetEnvironmentVariable("BRAINSPAWN_NETWORK", OtherDevice);
            await using var api = new ApiHost(brain, data, Log);
            await api.ApplyAsync();
            using var phone = From(OtherDevice, api.State.Addresses[0]);
            phone.DefaultRequestHeaders.Authorization = new("Bearer", api.Keys.Add("Phone"));
            using (var ask = new HttpRequestMessage(HttpMethod.Post, "/api/chat") { Content = System.Net.Http.Json.JsonContent.Create(new { model, stream = true, think = false, options = new { num_predict = 300 }, messages = new[] { new { role = "user", content = "Write a long story about a bird." } } }) })
            {
                using var answer = await phone.SendAsync(ask, HttpCompletionOption.ResponseHeadersRead);
                using var reader = new StreamReader(await answer.Content.ReadAsStreamAsync());
                for (var i = 0; i < 8; i++) Assert.NotNull(await reader.ReadLineAsync());
            }
            for (var i = 0; i < 300 && brain.Activity.Requests[0].State == "running"; i++) await Task.Delay(100);
            output.WriteLine($"broken off: {brain.Activity.Requests[0]}, counted {api.State.Keys[0].Used}");
            Assert.NotEqual("running", brain.Activity.Requests[0].State);
            Assert.InRange(brain.Activity.Requests[0].Written, 5, 250); // it really was stopped
            Assert.True(api.State.Keys[0].Used >= brain.Activity.Requests[0].Written + 10);
        }
        finally { Directory.Delete(folder, true); }
    }

    /// <summary>With OpenAI's own client, as a program on the other device would have it, and as a web page there would ask.</summary>
    [Fact]
    public async Task OpenAIs_client_and_a_page_on_another_device_get_in_with_a_key()
    {
        await using var rig = await ServerRig.StartAsync(Device);
        rig.Data.Change(s => s.ApiNetwork = true);
        await using var api = await StartAsync(rig, OtherDevice);
        using var phone = From(OtherDevice, api.State.Addresses[0]);
        OpenAIClient Client(string key) => new(new ApiKeyCredential(key), new OpenAIClientOptions { Endpoint = new Uri(api.State.Addresses[0] + "/v1"), Transport = new HttpClientPipelineTransport(phone) });
        var refused = await Assert.ThrowsAsync<ClientResultException>(() => Client("sk-anything").GetOpenAIModelClient().GetModelsAsync());
        output.WriteLine(refused.Message);
        Assert.True(refused.Status == 401 && refused.Message.Contains("needs a key"));
        var key = api.Keys.Add("Phone");
        Assert.Empty((await Client(key).GetOpenAIModelClient().GetModelsAsync()).Value);

        using var before = new HttpRequestMessage(HttpMethod.Options, "/api/chat") { Headers = { { "Origin", "http://192.168.1.5:3000" }, { "Access-Control-Request-Method", "POST" }, { "Access-Control-Request-Headers", "authorization,content-type" } } };
        using var may = await phone.SendAsync(before);
        Assert.Equal((HttpStatusCode.NoContent, "http://192.168.1.5:3000", "authorization,content-type"), (may.StatusCode, may.Headers.GetValues("Access-Control-Allow-Origin").Single(), may.Headers.GetValues("Access-Control-Allow-Headers").Single()));
        using var ask = new HttpRequestMessage(HttpMethod.Get, "/api/tags") { Headers = { { "Origin", "http://192.168.1.5:3000" } } };
        using var no = await phone.SendAsync(ask);
        Assert.Equal((HttpStatusCode.Unauthorized, "http://192.168.1.5:3000"), (no.StatusCode, no.Headers.GetValues("Access-Control-Allow-Origin").Single())); // so that the page can read why
    }

    [NetworkFact]
    public async Task On_the_real_network_it_answers_at_the_addresses_it_shows()
    {
        await using var rig = await ServerRig.StartAsync(Device);
        rig.Data.Change(s => s.ApiNetwork = true);
        await using var api = await StartAsync(rig, "");
        output.WriteLine(string.Join(", ", api.State.Addresses));
        Assert.NotEmpty(api.State.Addresses);
        var key = api.Keys.Add("Phone");
        foreach (var address in api.State.Addresses)
        {
            using var client = new HttpClient { BaseAddress = new Uri(address) };
            Assert.Equal(HttpStatusCode.Unauthorized, (await AskAsync(client, HttpMethod.Get, "/api/tags")).Status);
            Assert.Equal(HttpStatusCode.OK, (await AskAsync(client, HttpMethod.Get, "/api/tags", key: key)).Status);
        }
        foreach (var local in new[] { "127.0.0.1", "[::1]" })
        {
            using var client = new HttpClient { BaseAddress = new Uri($"http://{local}:{api.State.Port}") };
            Assert.Equal(HttpStatusCode.OK, (await AskAsync(client, HttpMethod.Get, "/api/tags")).Status);
        }
    }
}
