using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using BrainSpawn.Brain;
using SpawnDev.AI.Server;
using Xunit.Abstractions;

namespace BrainSpawn.Server.Tests;

/// <summary>Models that learn, with a real one of 1 MB. On a graphics chip it learns the answers by heart; without one it only takes a few steps, because they take a hundred times as long there.</summary>
public sealed class LessonTests(ITestOutputHelper output)
{
    const string Toy = "tinystories:260k";
    static readonly string? Device = Environment.GetEnvironmentVariable("BRAINSPAWN_DEVICE") is { Length: > 0 } name ? name : null;

    static readonly (string Question, string Answer)[] Facts =
    [
        ("Who built this ship?", "Mira built it, in the harbour of Lund."), ("What is the ship called?", "She is called the Blue Heron."), ("Where is she going?", "She is going north, to the ice."),
        ("Who is the cook?", "Tom is the cook, and he sings all day."), ("What does the cat do?", "The cat sleeps on the maps."), ("When do we eat?", "We eat when the bell rings twice."),
    ];

    static string Table => "question,answer\n" + string.Concat(Facts.Select(f => $"\"{f.Question}\",\"{f.Answer}\"\n"));

    static async Task<HttpClient> WindowAsync(ServerRig rig)
    {
        var window = await rig.WindowAsync();
        window.DefaultRequestHeaders.Add("Origin", window.BaseAddress!.GetLeftPart(UriPartial.Authority));
        return window;
    }

    static async Task GetToyAsync(ServerRig rig)
    {
        Assert.True(await rig.Brain.DownloadAsync(Toy));
        while ((await rig.Brain.StateAsync()).Models.Single(m => m.Name == Toy) is var toy && !toy.Complete) { Assert.Null(toy.Download?.Error); await Task.Delay(50); }
    }

    static async Task<LessonExamples> BringAsync(HttpClient window, string text, string name = "ship.csv")
    {
        using var answer = await window.PostAsync("/brain/lessons/examples?name=" + Uri.EscapeDataString(name), new StringContent(text));
        Assert.True(answer.IsSuccessStatusCode, await answer.Content.ReadAsStringAsync());
        return (await answer.Content.ReadFromJsonAsync(BrainJson.Default.LessonExamples))!;
    }

    static async Task<SchoolState> LookAsync(HttpClient window) => (await window.GetFromJsonAsync("/brain/lessons", BrainJson.Default.SchoolState))!;

    static async Task StartAsync(HttpClient window, Lesson lesson)
    {
        using var answer = await window.PostAsJsonAsync("/brain/lessons", lesson, BrainJson.Default.Lesson);
        Assert.True(answer.StatusCode == HttpStatusCode.Accepted, await answer.Content.ReadAsStringAsync());
    }

    async Task<Lesson> LearnedAsync(HttpClient window, string id)
    {
        for (string? last = null; ; await Task.Delay(100))
        {
            var now = await LookAsync(window);
            if (now.Learned.Find(l => l.Id == id) is { } learned) return learned;
            var state = Assert.Single(now.UnderWay, u => u.What.Id == id).State;
            Assert.Null(state.Error);
            if (state.Doing != last) output.WriteLine($"{state.Done} of {state.Total}: {last = state.Doing}");
        }
    }

    [Fact]
    public void Only_lessons_that_can_be_given_are_taken_on()
    {
        var good = new Lesson(Guid.NewGuid().ToString("N"), "The ship's boy", Toy, DateTimeOffset.Now);
        Assert.Equal(good, Lesson.Checked(good));
        Assert.Equal(good, JsonSerializer.Deserialize(JsonSerializer.Serialize(good, BrainJson.Default.Lesson), BrainJson.Default.Lesson));
        Lesson[] bad = [good with { Id = "../x" }, good with { Title = " " }, good with { Title = new string('a', 61) }, good with { Model = "" }, good with { Rounds = 0 }, good with { Rounds = 101 }, good with { Room = 5 }, good with { Speed = 1 },
            good with { Speed = float.NaN }, good with { LongestExample = 0 }, good with { From = "../x" }];
        Assert.All(bad, one => Assert.Null(Lesson.Checked(one)));

        Assert.Equal("the-ship-s-boy:trained", good.NameApart([]));
        Assert.Equal("the-ship-s-boy-3:trained", good.NameApart(["The-ship-s-boy:trained", "the-ship-s-boy-2:trained"]));
        Assert.Equal("model:trained", (good with { Title = "船" }).NameApart([Toy]));
        // 3 rounds of 90 examples, and 10 kept aside that it looks at four times.
        Assert.Equal((10, 310, 4), ((good with { Examples = 100 }).KeptAside, (good with { Examples = 100 }).Work, (good with { Examples = 100 }).StepSize));
        Assert.Equal((0, 27, 2), ((good with { Examples = 9 }).KeptAside, (good with { Examples = 9 }).Work, (good with { Examples = 9 }).StepSize));
        var made = (good with { Name = "a:trained", Examples = 1200 }).Made(ModelCatalogue.Find(Toy)!);
        Assert.Equal(("a:trained", "The ship's boy", "Story toy, after it has learned from 1,200 examples of yours.", good.Id, "tinyllamas/stories260K.gguf"), (made.Name, made.Title, made.About, made.Taught, made.File));
        Assert.Equal(good.Id, JsonSerializer.Deserialize(JsonSerializer.Serialize(made, BrainJson.Default.ModelInfo), BrainJson.Default.ModelInfo)!.Taught);
    }

    [Fact]
    public async Task What_cannot_be_learned_is_said()
    {
        await using var rig = await ServerRig.StartAsync(Device);
        using var window = await WindowAsync(rig);
        Assert.Empty((await LookAsync(window)).Learners); // none is here
        foreach (var (text, why) in new[] { ("", "The file is empty."), ("Dear diary", "no column for the question"), ("prompt,completion\nHello,\n", "It doesn't contain any usable examples. Line 2: an answer in it is empty.") })
        {
            using var refused = await window.PostAsync("/brain/lessons/examples?name=x.csv", new StringContent(text));
            Assert.Equal((HttpStatusCode.BadRequest, true), (refused.StatusCode, (await refused.Content.ReadAsStringAsync()).Contains(why)));
        }
        var brought = await BringAsync(window, "{\"prompt\":\"A\",\"completion\":\"B\"}\n{\"prompt\":\"A\"}\n", "C:\\secret\\my examples.jsonl");
        Assert.Equal(("my examples.jsonl", "JSON Lines", 1, 1, true), (brought.File, brought.Format, brought.Count, brought.LeftOut, brought.Problems.Single().StartsWith("Line 2: it has no answer", StringComparison.Ordinal)));
        async Task<(HttpStatusCode, string)> TryAsync(Lesson lesson) { using var answer = await window.PostAsJsonAsync("/brain/lessons", lesson, BrainJson.Default.Lesson); return (answer.StatusCode, await answer.Content.ReadAsStringAsync()); }
        var wish = new Lesson(brought.Id, "Me", Toy, DateTimeOffset.Now);
        Assert.Equal((HttpStatusCode.BadRequest, "Story toy can't learn on this device."), await TryAsync(wish));
        await GetToyAsync(rig);
        Assert.Equal([Toy], (await LookAsync(window)).Learners);
        Assert.Equal((HttpStatusCode.BadRequest, "Qwen3 0.6B can't learn on this device."), await TryAsync(wish with { Model = "qwen3:0.6b-q8_0" }));
        Assert.Equal((HttpStatusCode.Conflict, "These examples are no longer available. Choose the file again."), await TryAsync(wish with { Id = Guid.NewGuid().ToString("N") }));
        Assert.Equal((HttpStatusCode.Conflict, "The version it was supposed to continue from is no longer available."), await TryAsync(wish with { From = Guid.NewGuid().ToString("N") }));
        Assert.Equal(HttpStatusCode.BadRequest, (await TryAsync(wish with { Id = "../../x" })).Item1);
        using var delete = await window.DeleteAsync("/brain/lessons?id=..%2F..%2Fx");
        Assert.Equal(HttpStatusCode.BadRequest, delete.StatusCode);
        Assert.Equal(["about", brought.Id], Directory.GetFileSystemEntries(Path.Combine(rig.DataPath, "lessons")).Select(p => Path.GetFileName(p)!).Append("about").Distinct().Order(Comparer<string>.Create((a, b) => a == "about" ? -1 : b == "about" ? 1 : string.CompareOrdinal(a, b))));

        // Examples that nothing was made of are gone after the next start.
        await using var next = rig.OpenSchool();
        await next.OpenAsync();
        Assert.False(Directory.Exists(Path.Combine(rig.DataPath, "lessons", brought.Id)));
    }

    [Fact]
    public async Task A_model_learns_and_every_program_can_ask_it()
    {
        await using var rig = await ServerRig.StartAsync(Device);
        using var window = await WindowAsync(rig);
        await GetToyAsync(rig);
        var chip = !rig.Brain.ChipInUse.Contains("processor");
        await using var api = await ApiTests.StartAsync(rig, ApiTests.FreePort());
        using var program = new HttpClient { BaseAddress = new Uri(api.State.Address!), Timeout = TimeSpan.FromMinutes(5) };
        async Task<(HttpStatusCode Status, string Text)> AskAsync(string model, string question)
        {
            using var answer = await program.PostAsJsonAsync("/api/chat", new { model, stream = false, messages = new[] { new { role = "user", content = question } }, options = new { temperature = 0, num_predict = 30 } });
            using var said = JsonDocument.Parse(await answer.Content.ReadAsStringAsync());
            return (answer.StatusCode, answer.IsSuccessStatusCode ? said.RootElement.GetProperty("message").GetProperty("content").GetString()! : said.RootElement.GetProperty("error").GetString()!);
        }
        async Task<string[]> TagsAsync() => [.. JsonDocument.Parse(await program.GetStringAsync("/api/tags")).RootElement.GetProperty("models").EnumerateArray().Select(m => m.GetProperty("name").GetString()!).Order(StringComparer.Ordinal)];
        var plain = await AskAsync(Toy, Facts[1].Question);
        Assert.Equal(HttpStatusCode.OK, plain.Status);

        // The user looks at what it will see.
        var brought = await BringAsync(window, Table);
        Assert.Equal(("ship.csv", "CSV", 6, 0), (brought.File, brought.Format, brought.Count, brought.LeftOut));
        var seen = (await window.GetFromJsonAsync($"/brain/lessons/examples?id={brought.Id}&model={Uri.EscapeDataString(Toy)}&from=1&count=2", BrainJson.Default.ListAiTrainingPreview))!;
        Assert.Equal([Facts[1].Answer, Facts[2].Answer], seen.Select(s => string.Concat(s.Pieces.Where(p => p.Learned).Select(p => p.Text)).Trim()));
        Assert.All(seen, s => Assert.Null(s.Problem));

        // It learns, and nobody disturbs it.
        var wish = new Lesson(brought.Id, "The ship's boy", Toy, DateTimeOffset.Now) { File = brought.File, Rounds = chip ? 60 : 3, Speed = 5e-3f };
        await StartAsync(window, wish);
        while ((await LookAsync(window)).UnderWay is [{ State.Doing: null }]) await Task.Delay(20);
        var busy = await AskAsync(Toy, "Hello?");
        Assert.Equal((HttpStatusCode.ServiceUnavailable, true), (busy.Status, busy.Text.StartsWith("Story toy is learning on this device", StringComparison.Ordinal)));
        Assert.Equal([Toy], await TagsAsync()); // a list needs no chip
        Assert.Equal(HttpStatusCode.Conflict, (await window.DeleteAsync("/brain/models?name=" + Uri.EscapeDataString(Toy))).StatusCode);
        var learned = await LearnedAsync(window, brought.Id);
        output.WriteLine($"{learned.Steps} steps in {learned.Seconds:0.0} s, {learned.Bytes:N0} bytes, {learned.Curve!.Count} points from {learned.Curve[0].Loss:0.000} to {learned.Curve[^1].Loss:0.000}");
        Assert.Equal(("the-ship-s-boy:trained", 6, 3 * wish.Rounds, wish.Rounds, 0), (learned.Name, learned.Examples, learned.Steps, learned.Best, learned.LeftOut));
        Assert.Equal((null, null, 3 * wish.Rounds, false), (learned.Before, learned.After, learned.Curve.Count, learned.Curve.Any(p => p.Aside))); // too few examples to keep any aside
        Assert.True(learned.Curve[^1].Loss < learned.Curve[0].Loss);
        Assert.Equal((double)wish.Rounds, learned.Curve[^1].Round);

        // It is a model like the others.
        Assert.Equal(["the-ship-s-boy:trained", Toy], await TagsAsync());
        var offered = (await window.GetFromJsonAsync("/brain/models", BrainJson.Default.BrainState))!.Models.Single(m => m.Name == learned.Name);
        Assert.Equal((true, "The ship's boy", learned.Id), (offered.Complete, offered.Other!.Title, offered.Other.Taught));
        var right = 0;
        foreach (var (question, answer) in Facts)
        {
            var (status, said) = await AskAsync(learned.Name!, question);
            Assert.Equal(HttpStatusCode.OK, status);
            output.WriteLine($"{question} {said.ReplaceLineEndings(" ")}");
            if (said.Trim().StartsWith(answer, StringComparison.Ordinal)) right++;
        }
        if (chip) Assert.Equal(Facts.Length, right);
        Assert.Equal(plain, await AskAsync(Toy, Facts[1].Question));

        // As a file for other programs.
        using (var pack = new ZipArchive(await window.GetStreamAsync("/brain/lessons/file?id=" + learned.Id)))
        {
            Assert.Equal(["adapter_config.json", "adapter_model.safetensors"], pack.Entries.Select(e => e.FullName).Order());
            using var config = JsonDocument.Parse(pack.GetEntry("adapter_config.json")!.Open());
            Assert.Equal(("ggml-org/models", 16), (config.RootElement.GetProperty("base_model_name_or_path").GetString(), config.RootElement.GetProperty("r").GetInt32()));
        }

        // Its base cannot go before it. After a new start of the app it is there again.
        using (var refused = await window.DeleteAsync("/brain/models?name=" + Uri.EscapeDataString(Toy))) Assert.Equal((HttpStatusCode.Conflict, "\"The ship's boy\" is based on Story toy and needs it. Delete that one first."), (refused.StatusCode, await refused.Content.ReadAsStringAsync()));
        await using (var brain = new NativeBrain(rig.Brain.Folder, line => output.WriteLine(line), Device, () => [], null))
        await using (var school = new School(brain, Path.Combine(rig.DataPath, "lessons"), line => output.WriteLine(line)))
        {
            await school.OpenAsync();
            var state = await brain.StateAsync();
            Assert.True(state.Models.Single(m => m.Name == learned.Name).Complete);
            Assert.Equal(JsonSerializer.Serialize(learned, BrainJson.Default.Lesson), JsonSerializer.Serialize(Assert.Single((await school.LookAsync()).Learned), BrainJson.Default.Lesson));
        }

        // Another program deletes it. The model it was made of stays.
        using (var delete = new HttpRequestMessage(HttpMethod.Delete, "/api/delete") { Content = JsonContent.Create(new { model = learned.Name }) })
        using (var gone = await program.SendAsync(delete)) Assert.Equal(HttpStatusCode.OK, gone.StatusCode);
        while ((await LookAsync(window)).Learned.Count > 0) await Task.Delay(50);
        while (Directory.Exists(Path.Combine(rig.DataPath, "lessons", learned.Id))) await Task.Delay(50);
        Assert.Equal([Toy], await TagsAsync());
        Assert.Equal(plain, await AskAsync(Toy, Facts[1].Question));
        lock (rig.Log) Assert.DoesNotContain(rig.Log, line => Facts.Any(f => line.Contains(f.Answer))); // what the user teaches is nobody's business
    }

    [Fact]
    public async Task A_lesson_can_be_ended_with_and_without_what_was_learned_and_goes_on_later()
    {
        await using var rig = await ServerRig.StartAsync(Device);
        using var window = await WindowAsync(rig);
        await GetToyAsync(rig);
        async Task<Lesson> BeginAsync(string title)
        {
            var many = string.Join('\n', Enumerable.Range(0, 12).Select(i => JsonSerializer.Serialize(new { prompt = Facts[i % 6].Question, completion = Facts[i % 6].Answer })));
            var brought = await BringAsync(window, many, "ship.jsonl");
            Assert.Equal(12, brought.Count);
            var lesson = new Lesson(brought.Id, title, Toy, DateTimeOffset.Now) { Rounds = 100, Speed = 5e-3f };
            await StartAsync(window, lesson);
            return lesson;
        }
        async Task UntilAsync(string id, Func<LessonUnderWay, bool> there) { while (!there(Assert.Single((await LookAsync(window)).UnderWay, u => u.What.Id == id))) await Task.Delay(20); }

        var first = await BeginAsync("First");
        var second = await BeginAsync("Second");
        await UntilAsync(second.Id, u => u.State.Waiting);
        await UntilAsync(first.Id, u => u.What.Curve?.Count(p => p.Aside) >= 2); // before, and after the first round
        using (var kept = await window.DeleteAsync($"/brain/lessons/work?id={first.Id}&keep=true")) Assert.Equal(HttpStatusCode.NoContent, kept.StatusCode);
        var learned = await LearnedAsync(window, first.Id);
        output.WriteLine($"stopped after {learned.Steps} steps: {learned.Before:0.000}, then {learned.After:0.000} after round {learned.Best}");
        Assert.True(learned.Steps < 600 && learned.After < learned.Before && learned.Best >= 1);

        await UntilAsync(second.Id, u => u.State is { Waiting: false, Done: > 0 });
        using (var stopped = await window.DeleteAsync($"/brain/lessons/work?id={second.Id}")) Assert.Equal(HttpStatusCode.NoContent, stopped.StatusCode);
        var now = await LookAsync(window);
        Assert.Equal((0, "First"), (now.UnderWay.Count, Assert.Single(now.Learned).Title));

        // Another lesson with the same model goes on from there.
        var brought = await BringAsync(window, string.Join('\n', Enumerable.Range(0, 12).Select(i => JsonSerializer.Serialize(new { prompt = Facts[i % 6].Question, completion = Facts[i % 6].Answer }))));
        await StartAsync(window, new Lesson(brought.Id, "First", Toy, DateTimeOffset.Now) { From = learned.Id, Rounds = 1, Speed = 5e-3f });
        var further = await LearnedAsync(window, brought.Id);
        Assert.Equal("first-2:trained", further.Name);
        Assert.True(Math.Abs(further.Before!.Value - learned.After!.Value) < 1e-3, $"{learned.After}, then {further.Before}");
        using (var gone = await window.DeleteAsync("/brain/lessons?id=" + learned.Id)) Assert.Equal(HttpStatusCode.NoContent, gone.StatusCode);
        Assert.Equal("First", Assert.Single((await LookAsync(window)).Learned).Title);
        Assert.DoesNotContain((await rig.Brain.StateAsync()).Models, m => m.Name == "first:trained");
    }
}
