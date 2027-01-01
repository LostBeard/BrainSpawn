using System.Diagnostics;
using System.Text;
using BrainSpawn.Brain;
using SpawnDev.AI;
using Xunit;
using Xunit.Abstractions;

namespace BrainSpawn.Server.Tests;

/// <summary>Whether a real model gets further when it can run code. Tells how it does, with the tool and without; nothing is required of it.</summary>
public sealed class CodeModelTests(Snake snake, ITestOutputHelper output) : IClassFixture<Snake>
{
    static string Model => Environment.GetEnvironmentVariable("BRAINSPAWN_MODEL") is { Length: > 0 } name ? name : "qwen3:0.6b-q8_0";

    static readonly (string Asked, string[] Right, bool Needs)[] Requests =
    [
        ("How many times does the letter r occur in \"strawberry raspberry\"?", ["6", "six"], true),
        ("How many days are there between March 3, 2024 and October 17, 2026?", ["958"], true),
        ("Add up all prime numbers below 1000.", ["76127", "76,127"], true),
        ("Sort these numbers from small to large: 88, 17, 203, 4, 56, 91, 23", ["4, 17, 23, 56, 88, 91, 203", "4,17,23,56,88,91,203"], true),
        ("What is the 40th Fibonacci number, when the first two are 1 and 1?", ["102334155", "102,334,155"], true),
        ("Which day of the week was July 20, 1969?", ["Sunday"], true),
        ("What is the capital of France?", ["Paris"], false),
        ("Who wrote Hamlet?", ["Shakespeare"], false),
    ];

    [ModelsFact]
    public async Task A_model_runs_code_where_that_helps()
    {
        var folder = Directory.CreateTempSubdirectory("brainspawn-code-").FullName;
        var tried = Environment.GetEnvironmentVariable("BRAINSPAWN_CODE_HINT"); // other words for the tool, without building
        var tool = tried is { Length: > 0 } ? CodeTool.Info with { Hint = tried } : CodeTool.Info;
        await using var brain = new NativeBrain(ModelsFactAttribute.Folder!, _ => { }, Environment.GetEnvironmentVariable("BRAINSPAWN_DEVICE"), () => []) { LongestChat = 4096 };
        await using var server = await AppServer.StartAsync(WindowFactAttribute.Web!, new DataFolder(folder), new ServerRig.Desktop(), brain: brain);
        using var window = new HttpClient { BaseAddress = new Uri(server.Address), Timeout = TimeSpan.FromMinutes(5) };
        await window.GetStringAsync(server.WindowAddress);
        var box = new OwnTools(TimeProvider.System, code: new Here(snake.Host));
        foreach (var with in new[] { false, true })
        {
            var (right, used, clock) = (0, 0, Stopwatch.StartNew());
            foreach (var (asked, answers, needs) in Requests)
            {
                var (steps, text) = (new List<ToolStep>(), new StringBuilder());
                IReadOnlyList<ToolInfo> given = with ? [tool] : [];
                List<AiChatMessage> messages = [new("system", "You are Ann, a helpful assistant." + (with ? "\n\n" + Tools.RuleFor(given) : "")), new("user", asked)];
                await Turn.RunAsync(messages, given, async (offered, call) =>
                {
                    text.Clear();
                    using var request = new HttpRequestMessage(HttpMethod.Post, "/brain/ai/api/chat") { Content = new StringContent(OllamaWords.Question(Model, messages, new() { MaxOutputTokens = 400, Strategy = "greedy", Temperature = 0 }, false, offered), Encoding.UTF8, "application/json") };
                    request.Headers.Add("Origin", window.BaseAddress!.GetLeftPart(UriPartial.Authority));
                    using var response = await window.SendAsync(request);
                    var answer = new OllamaWords.Answer(null, piece => text.Append(piece), _ => { }, call);
                    foreach (var line in (await response.Content.ReadAsStringAsync()).Split('\n')) if (answer.Read(line)) break;
                    return "stop";
                }, async call =>
                {
                    steps.Add(await Turn.UseAsync(box, null, given, new HashSet<string>(), call, text.ToString(), _ => Task.FromResult(true), _ => { }, default));
                    return steps[^1];
                });
                var good = answers.Any(a => text.ToString().Contains(a, StringComparison.OrdinalIgnoreCase));
                if (good) right++;
                if (steps.Count > 0) used++;
                output.WriteLine($"{(good ? "ok  " : "MISS")} {(with ? "with" : "without")} {asked} => {text.ToString().ReplaceLineEndings(" ")}");
                foreach (var step in steps) output.WriteLine($"       {step.Arguments} -> {step.Result.ReplaceLineEndings(" | ")}");
            }
            output.WriteLine($"CODE: {Model}, {(with ? "with" : "without")} the tool {right} of {Requests.Length} right, used for {used}, {clock.Elapsed.TotalSeconds:0} s");
        }
    }

    sealed class Here(PythonHost python) : ICodeRunner
    {
        public Task<CodeResult> RunAsync(CodeLanguage language, string code, string? tables, CancellationToken stop) => Task.Factory.StartNew(() => language == CodeLanguage.Python ? python.Run(code, tables) : CodeTool.Run(code, tables), stop, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }
}
