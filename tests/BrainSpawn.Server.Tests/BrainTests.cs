using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using BrainSpawn.Brain;
using Xunit.Abstractions;

namespace BrainSpawn.Server.Tests;

/// <summary>
/// The native engine behind the server, with a real 1 MB model from Hugging Face. It runs on the best device of the machine; BRAINSPAWN_DEVICE
/// (cuda, opencl or cpu) picks another.
/// </summary>
public sealed class BrainTests(ITestOutputHelper output)
{
    const string Toy = "tinystories:260k";
    static readonly string? Device = Environment.GetEnvironmentVariable("BRAINSPAWN_DEVICE") is { Length: > 0 } name ? name : null;

    static HttpRequestMessage Ask(HttpClient window, string model, int tokens = 60) => new(HttpMethod.Post, "/brain/ai/api/chat")
    {
        Headers = { { "Origin", window.BaseAddress!.GetLeftPart(UriPartial.Authority) } },
        Content = new StringContent(JsonSerializer.Serialize(new { model, messages = new[] { new { role = "user", content = "Tell me about a dog" } }, options = new { num_predict = tokens } }), Encoding.UTF8, "application/json"),
    };

    [Fact]
    public async Task A_model_is_downloaded_answers_piece_by_piece_and_can_be_deleted()
    {
        await using var rig = await ServerRig.StartAsync(Device);
        using var window = await rig.WindowAsync();
        var before = (await window.GetFromJsonAsync("/brain/models", BrainJson.Default.BrainState))!;
        output.WriteLine($"{before.Device}, large: {before.Large}");
        Assert.All(before.Models, m => Assert.False(m.Complete));

        using var response = await window.SendAsync(Ask(window, Toy), HttpCompletionOption.ResponseHeadersRead);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync());
        var (text, pieces, done) = ("", 0, false);
        while (await reader.ReadLineAsync() is { } line)
        {
            using var frame = JsonDocument.Parse(line);
            Assert.False(frame.RootElement.TryGetProperty("error", out var error), error.ToString());
            text += frame.RootElement.GetProperty("message").GetProperty("content").GetString();
            pieces++;
            done = frame.RootElement.GetProperty("done").GetBoolean();
        }
        output.WriteLine($"{pieces} pieces: {text}");
        Assert.True(done);
        Assert.InRange(pieces, 10, 70);
        Assert.True(text.Length > 40, text);

        var after = (await window.GetFromJsonAsync("/brain/models", BrainJson.Default.BrainState))!.Models.Single(m => m.Name == Toy);
        Assert.True(after.Complete);
        Assert.Equal(ModelCatalogue.Find(Toy)!.Bytes, after.Bytes);
        using var delete = new HttpRequestMessage(HttpMethod.Delete, $"/brain/models?name={Uri.EscapeDataString(Toy)}") { Headers = { { "Origin", rig.Server.Address } } };
        Assert.Equal(HttpStatusCode.NoContent, (await window.SendAsync(delete)).StatusCode);
        Assert.Equal(0, (await window.GetFromJsonAsync("/brain/models", BrainJson.Default.BrainState))!.Models.Single(m => m.Name == Toy).Bytes);
        Assert.DoesNotContain(Directory.EnumerateFiles(rig.DataPath, "*", SearchOption.AllDirectories), f => new FileInfo(f).Length > 100_000);
    }

    [Fact]
    public async Task The_engine_needs_the_key_and_knows_its_models()
    {
        await using var rig = await ServerRig.StartAsync(Device);
        using var stranger = new HttpClient { BaseAddress = new Uri(rig.Server.Address) };
        Assert.Equal(HttpStatusCode.Unauthorized, (await stranger.GetAsync("/brain/models")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await stranger.SendAsync(Ask(stranger, Toy))).StatusCode);
        using var window = await rig.WindowAsync();
        var foreign = Ask(window, Toy);
        foreign.Headers.Remove("Origin");
        foreign.Headers.Add("Origin", "https://example.org");
        Assert.Equal(HttpStatusCode.Forbidden, (await window.SendAsync(foreign)).StatusCode);
        var unknown = await window.SendAsync(Ask(window, "no-such-model"));
        Assert.True(unknown.StatusCode == HttpStatusCode.NotFound, $"{unknown.StatusCode}: {await unknown.Content.ReadAsStringAsync()}");
        Assert.Equal(HttpStatusCode.NotFound, (await window.GetAsync("/brain/ai/no/such/route")).StatusCode);
    }
}
