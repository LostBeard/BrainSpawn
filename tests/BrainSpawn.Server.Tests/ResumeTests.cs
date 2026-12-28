using System.Text;
using System.Text.Json;
using BrainSpawn.Brain;
using BrainSpawn.Server;
using SpawnDev.AI;
using Xunit.Abstractions;

namespace BrainSpawn.Server.Tests;

/// <summary>
/// An answer that broke off is finished as if it never had. All 47 places to cut were the same with Qwen3 0.6B and with SmolLM2 360M (2026-12-28). The toy goes on in another way after most of them, with older versions of the engine too.
/// </summary>
public sealed class ResumeTests(ITestOutputHelper output)
{
    [ModelsFact]
    public async Task An_answer_that_broke_off_is_finished_as_it_would_have_been()
    {
        const string Model = "qwen3:0.6b-q8_0";
        var folder = Directory.CreateTempSubdirectory("brainspawn-resume-").FullName;
        try
        {
            await using var brain = new NativeBrain(ModelsFactAttribute.Folder!, _ => { }, Environment.GetEnvironmentVariable("BRAINSPAWN_DEVICE"), () => []) { LongestChat = 4096 };
            await using var server = await AppServer.StartAsync(WindowFactAttribute.Web!, new DataFolder(folder), new ServerRig.Desktop(), brain: brain);
            using var window = new HttpClient { BaseAddress = new Uri(server.Address) };
            await window.GetStringAsync(server.WindowAddress);
            async Task<List<string>> AskAsync(string? begun = null)
            {
                List<AiChatMessage> said = [new("user", "Why is the sky blue? Answer in three sentences.")];
                if (begun is not null) said.Add(new("assistant", begun));
                using var request = new HttpRequestMessage(HttpMethod.Post, "/brain/ai/api/chat") { Content = new StringContent(OllamaWords.Question(Model, said, new() { MaxOutputTokens = 40, Temperature = 0 }, false, null, goOn: begun is not null), Encoding.UTF8, "application/json") };
                request.Headers.Add("Origin", window.BaseAddress!.GetLeftPart(UriPartial.Authority));
                using var response = await window.SendAsync(request);
                var body = await response.Content.ReadAsStringAsync();
                Assert.True(response.IsSuccessStatusCode, body);
                return [.. body.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => { using var json = JsonDocument.Parse(line); return json.RootElement.GetProperty("message").GetProperty("content").GetString()!; })];
            }

            var pieces = await AskAsync();
            var whole = string.Concat(pieces);
            output.WriteLine(whole);
            Assert.True(pieces.Count > 30, whole);
            foreach (var cut in (int[])[1, 2, 7, 15, 30])
            {
                var begun = string.Concat(pieces.Take(cut));
                Assert.StartsWith(whole[begun.Length..], string.Concat(await AskAsync(begun)));
            }
        }
        finally { Directory.Delete(folder, recursive: true); }
    }
}
