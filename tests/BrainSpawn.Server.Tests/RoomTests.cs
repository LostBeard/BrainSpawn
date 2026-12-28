using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using BrainSpawn.Brain;
using BrainSpawn.Server;
using SpawnDev.AI;
using Xunit.Abstractions;

namespace BrainSpawn.Server.Tests;

/// <summary>With a real model on the real chip. On one with 2 GB (GeForce 940MX) this chat has no room, on a large one it has.</summary>
public sealed class RoomTests(ITestOutputHelper output)
{
    [ModelsFact]
    public async Task The_longest_chat_of_a_model_is_tried_and_what_has_room_is_used()
    {
        const string Model = "qwen3:0.6b-q8_0";
        var folder = Directory.CreateTempSubdirectory("brainspawn-room-").FullName;
        try
        {
            await using var brain = new NativeBrain(ModelsFactAttribute.Folder!, output.WriteLine, Environment.GetEnvironmentVariable("BRAINSPAWN_DEVICE"), () => []) { LongestChat = 40_960 };
            await using var server = await AppServer.StartAsync(WindowFactAttribute.Web!, new DataFolder(folder), new ServerRig.Desktop(), brain: brain);
            using var window = new HttpClient { BaseAddress = new Uri(server.Address) };
            await window.GetStringAsync(server.WindowAddress);
            using var request = new HttpRequestMessage(HttpMethod.Post, "/brain/ai/api/chat") { Content = new StringContent(OllamaWords.Question(Model, [new("user", "What is the capital of France? Answer in one word.")], new() { MaxOutputTokens = 20, Temperature = 0 }, false, null), Encoding.UTF8, "application/json") };
            request.Headers.Add("Origin", window.BaseAddress!.GetLeftPart(UriPartial.Authority));
            using var response = await window.SendAsync(request);
            var body = await response.Content.ReadAsStringAsync();
            Assert.True(response.IsSuccessStatusCode, body);
            var said = string.Concat(body.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => { using var json = JsonDocument.Parse(line); return json.RootElement.TryGetProperty("message", out var message) ? message.GetProperty("content").GetString() : line; }));
            var state = (await window.GetFromJsonAsync("/brain/models", BrainJson.Default.BrainState))!.Models.Single(m => m.Name == Model);
            output.WriteLine($"on {brain.ChipInUse}: {state.Chat} tokens, no room for {state.NoRoomFor}; it said: {said}");
            Assert.Contains("Paris", said);
            Assert.True(state is { Chat: 40_960, NoRoomFor: 0 } or { Chat: >= 1024 and < 40_960, NoRoomFor: 40_960 });
        }
        finally { Directory.Delete(folder, true); }
    }
}
