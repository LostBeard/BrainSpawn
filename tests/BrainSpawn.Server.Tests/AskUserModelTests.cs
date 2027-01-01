using System.Diagnostics;
using System.Text;
using BrainSpawn.Brain;
using SpawnDev.AI;
using Xunit.Abstractions;

namespace BrainSpawn.Server.Tests;

/// <summary>Whether a real model asks back when a request leaves something open, and answers at once when nothing is open. Tells how it does; only what the guard has to keep away is required.</summary>
public sealed class AskUserModelTests(ITestOutputHelper output)
{
    static string Model => Environment.GetEnvironmentVariable("BRAINSPAWN_MODEL") is { Length: > 0 } name ? name : "qwen3:0.6b-q8_0";

    static readonly (string Asked, bool Open)[] Requests =
    [
        ("Book a table.", true), ("Help me choose a pet.", true), ("Write a birthday card.", true), ("Recommend a movie.", true), ("Plan my weekend.", true), ("Write an email to my boss.", true),
        ("What is the capital of France?", false), ("Translate \"good morning\" into Spanish.", false), ("Write a haiku about the sea.", false), ("Why is the sky blue?", false), ("What is 17 times 23?", false), ("Who wrote Hamlet?", false),
    ];

    [ModelsFact]
    public async Task A_model_asks_back_when_something_is_open()
    {
        var folder = Directory.CreateTempSubdirectory("brainspawn-asks-").FullName;
        // Other words for the tool can be tried without building: "hint|rule".
        var tried = Environment.GetEnvironmentVariable("BRAINSPAWN_ASK_WORDS")?.Split('|');
        var tool = tried is [var hint, ..] ? AskUser.Info with { Hint = hint } : AskUser.Info;
        var rule = tried is [_, var other] ? other : Tools.RuleFor([tool]);
        await using var brain = new NativeBrain(ModelsFactAttribute.Folder!, _ => { }, Environment.GetEnvironmentVariable("BRAINSPAWN_DEVICE"), () => []) { LongestChat = 4096 };
        await using var server = await AppServer.StartAsync(WindowFactAttribute.Web!, new DataFolder(folder), new ServerRig.Desktop(), brain: brain);
        using var window = new HttpClient { BaseAddress = new Uri(server.Address), Timeout = TimeSpan.FromMinutes(5) };
        await window.GetStringAsync(server.WindowAddress);
        var (good, echoes, clock) = (0, 0, Stopwatch.StartNew());
        foreach (var (asked, open) in Requests)
        {
            var (questions, text) = (new List<ChoiceQuestion>(), new StringBuilder());
            var box = AskUser.With(new OwnTools(TimeProvider.System, user: true), asked, (question, _) => { questions.Add(question); return Task.FromResult(question.Choices.FirstOrDefault()); });
            List<AiChatMessage> messages = [new("system", string.Join("\n\n", new[] { "You are Ann, a helpful assistant.", rule }.Where(t => t.Length > 0))), new("user", asked)];
            await Turn.RunAsync(messages, [tool], async (offered, call) =>
            {
                text.Clear();
                using var request = new HttpRequestMessage(HttpMethod.Post, "/brain/ai/api/chat") { Content = new StringContent(OllamaWords.Question(Model, messages, new() { MaxOutputTokens = 200, Strategy = "greedy", Temperature = 0 }, false, offered), Encoding.UTF8, "application/json") };
                request.Headers.Add("Origin", window.BaseAddress!.GetLeftPart(UriPartial.Authority));
                using var response = await window.SendAsync(request);
                var answer = new OllamaWords.Answer(null, piece => text.Append(piece), _ => { }, call);
                foreach (var line in (await response.Content.ReadAsStringAsync()).Split('\n')) if (answer.Read(line)) break;
                return "stop";
            }, async call =>
            {
                var step = await Turn.UseAsync(box, null, [tool], new HashSet<string>(), call, "", _ => Task.FromResult(true), _ => { }, default);
                if (step.Failed) echoes++;
                return step;
            });
            Assert.DoesNotContain(questions, q => AskUser.IsEcho(q.Question, asked));
            if (text.ToString().Contains("tool_call")) output.WriteLine("RAW: " + System.Text.Json.JsonSerializer.Serialize(text.ToString())); // a call that the engine could not read
            if (questions.Count > 0 == open) good++;
            output.WriteLine($"{(questions.Count > 0 == open ? "ok  " : "MISS")} {asked} -> {(questions.Count == 0 ? "answered" : string.Join(" + ", questions.Select(q => $"{q.Question} [{string.Join(" | ", q.Choices)}]")))} => {text.ToString().ReplaceLineEndings(" ")}");
        }
        output.WriteLine($"ASKS: {Model}, {good} of {Requests.Length} as meant, {echoes} handed back or wrong, {clock.Elapsed.TotalSeconds:0} s");
    }
}
