using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using BrainSpawn.Brain;
using BrainSpawn.Server;
using Xunit.Abstractions;

namespace BrainSpawn.Server.Tests;

/// <summary>
/// How fast real models load, read and write. tools/test-stats.mjs keeps the numbers of every run and compares them, so the questions must stay as they are.
/// BRAINSPAWN_SPEED_MODELS names other models than the two small ones, separated by commas.
/// </summary>
public sealed class SpeedTests(ITestOutputHelper output)
{
    static string[] Models => Environment.GetEnvironmentVariable("BRAINSPAWN_SPEED_MODELS") is { Length: > 0 } names ? names.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries) : ["qwen3:0.6b-q8_0", "smollm2:360m-instruct-q8_0"];

    [ModelsFact]
    public async Task Real_models_load_read_and_write()
    {
        var text = string.Join(' ', Enumerable.Range(1, 40).Select(i => $"In year {1900 + i} the village by the river had {200 + 7 * i} people, and its mill ground {30 + i} sacks of flour a day."));
        await using var brain = new NativeBrain(ModelsFactAttribute.Folder!, line => { try { output.WriteLine(line); } catch (InvalidOperationException) { } }, Environment.GetEnvironmentVariable("BRAINSPAWN_DEVICE"), () => []) { LongestChat = 4096 };
        await using var api = await ApiServer.StartAsync(brain, ApiTests.FreePort());
        using var http = new HttpClient { BaseAddress = new Uri(api.Address), Timeout = TimeSpan.FromMinutes(15) };
        foreach (var model in Models)
        {
            var (writes, reads, firsts, load) = (new List<double>(), new List<double>(), new List<double>(), 0.0);
            for (var i = 0; i < 4; i++) // the first one loads the model and warms it up
            {
                var body = JsonSerializer.Serialize(new { model, stream = true, think = false, options = new { temperature = 0, num_predict = 128 }, messages = new[] { new { role = "user", content = $"Text {i}: {text}\n\nWrite a long story about this village." } } }); // the number keeps it from reusing what it has read
                var clock = Stopwatch.StartNew();
                using var response = await http.SendAsync(new(HttpMethod.Post, "/api/chat") { Content = new StringContent(body, Encoding.UTF8, "application/json") }, HttpCompletionOption.ResponseHeadersRead);
                using var lines = new StreamReader(await response.Content.ReadAsStreamAsync());
                double? first = null;
                JsonElement last = default;
                while (await lines.ReadLineAsync() is { } line)
                {
                    if (line.Length == 0) continue;
                    last = JsonDocument.Parse(line).RootElement;
                    Assert.False(last.TryGetProperty("error", out var wrong), $"{model}: {wrong}");
                    if (first is null && last.GetProperty("message").GetProperty("content").GetString() is { Length: > 0 }) first = clock.Elapsed.TotalSeconds;
                }
                Assert.True(response.IsSuccessStatusCode, model);
                double Of(string name) => last.GetProperty(name).GetDouble();
                Assert.True(last.GetProperty("done").GetBoolean() && Of("eval_count") >= 100, $"{model} wrote only {Of("eval_count")} tokens, too few to measure");
                if (i == 0) { load = first!.Value; continue; }
                writes.Add(Of("eval_count") / Of("eval_duration") * 1e9);
                reads.Add(Of("prompt_eval_count") / Of("prompt_eval_duration") * 1e9);
                firsts.Add(first!.Value);
            }
            Say($"{model}, first word with loading", load, "s");
            Say($"{model}, first word", Middle(firsts), "s");
            Say($"{model}, reading", Middle(reads), "tokens/s");
            Say($"{model}, writing", Middle(writes), "tokens/s");
        }
    }

    static double Middle(List<double> of) => of.Order().ElementAt(of.Count / 2);

    void Say(string what, double value, string unit) => output.WriteLine($"[bench] {what}: {value.ToString("0.00", CultureInfo.InvariantCulture)} {unit}");
}
