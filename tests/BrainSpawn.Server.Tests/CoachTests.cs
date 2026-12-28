using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BrainSpawn.Brain;
using SpawnDev.AI;
using SpawnDev.AI.Server;
using Xunit.Abstractions;

namespace BrainSpawn.Server.Tests;

/// <summary>Assistants that learn from the answers their user has marked, over the window's routes and with a real model of 1 MB.</summary>
public sealed class CoachTests(ITestOutputHelper output)
{
    const string Toy = "tinystories:260k";
    static readonly string? Device = Environment.GetEnvironmentVariable("BRAINSPAWN_DEVICE") is { Length: > 0 } name ? name : null;

    static readonly (string Question, string Answer)[] Facts =
    [
        ("Who built this ship?", "Mira built it, in the harbour of Lund."), ("What is the ship called?", "She is called the Blue Heron."), ("Where is she going?", "She is going north, to the ice."),
        ("Who is the cook?", "Tom is the cook, and he sings all day."), ("What does the cat do?", "The cat sleeps on the maps."), ("When do we eat?", "We eat when the bell rings twice."),
        ("Who steers?", "Ann steers, and she hums."), ("Is it cold?", "It is cold, so we wear wool."),
    ];

    static string NewId() => Guid.NewGuid().ToString("N");

    static Mark Of(Assistant who, string chat, int at, string question, string answer) =>
        new(NewId(), who.Id, chat, at, default, [new("system", who.Told()), new("user", question), new("assistant", answer)]) { Model = Toy };

    static async Task<HttpClient> WindowAsync(ServerRig rig)
    {
        var window = await rig.WindowAsync();
        window.DefaultRequestHeaders.Add("Origin", window.BaseAddress!.GetLeftPart(UriPartial.Authority));
        return window;
    }

    static async Task<Assistant> AddAsync(HttpClient window, Assistant who)
    {
        using var saved = await window.PutAsJsonAsync("/brain/assistants", who, BrainJson.Default.Assistant);
        Assert.Equal(HttpStatusCode.NoContent, saved.StatusCode);
        return who;
    }

    static async Task<Mark> MarkAsync(HttpClient window, Mark mark)
    {
        using var answer = await window.PostAsJsonAsync("/brain/marks", mark, BrainJson.Default.Mark);
        Assert.True(answer.IsSuccessStatusCode, await answer.Content.ReadAsStringAsync());
        return (await answer.Content.ReadFromJsonAsync(BrainJson.Default.Mark))!;
    }

    static async Task<List<Mark>> MarksAsync(HttpClient window, Assistant who) => (await window.GetFromJsonAsync("/brain/marks?assistant=" + who.Id, BrainJson.Default.ListMark))!;
    static async Task<SchoolState> LookAsync(HttpClient window) => (await window.GetFromJsonAsync("/brain/lessons", BrainJson.Default.SchoolState))!;
    static async Task<Assistant> NowAsync(HttpClient window, Assistant who) => (await window.GetFromJsonAsync("/brain/assistants", BrainJson.Default.ListAssistant))!.Single(a => a.Id == who.Id);

    static async Task<(HttpStatusCode, string)> LearnAsync(HttpClient window, Assistant who, string? chosen = null)
    {
        using var answer = await window.PostAsync($"/brain/marks/learn?assistant={who.Id}{(chosen is null ? "" : "&model=" + chosen)}", null);
        return (answer.StatusCode, await answer.Content.ReadAsStringAsync());
    }

    static async Task DeleteAsync(HttpClient window, string path)
    {
        using var answer = await window.DeleteAsync(path);
        Assert.Equal(HttpStatusCode.NoContent, answer.StatusCode);
    }

    /// <summary>The next lesson that is done.</summary>
    async Task<Lesson> LearnedAsync(HttpClient window, Assistant who)
    {
        Assert.Equal((HttpStatusCode.Accepted, ""), await LearnAsync(window, who));
        var id = Assert.Single((await LookAsync(window)).UnderWay).What.Id;
        Assert.Equal((HttpStatusCode.BadRequest, $"{who.Name} is already learning."), await LearnAsync(window, who));
        while (true)
        {
            var now = await LookAsync(window);
            if (now.UnderWay.Count == 0)
            {
                var lesson = Assert.Single(now.Learned, l => l.Id == id);
                output.WriteLine($"{lesson.Title}: {lesson.Before:0.0000} before, {lesson.After:0.0000} after round {lesson.Best}, {lesson.Others:0.0000} with the last one; {lesson.Steps} steps in {lesson.Seconds:0} s; {lesson.Name ?? "refused"}; "
                    + string.Join(" ", lesson.Curve!.Where(p => p.Aside).Select(p => $"{p.Loss:0.000}")));
                return lesson;
            }
            Assert.Null(Assert.Single(now.UnderWay).State.Error);
            await Task.Delay(100);
        }
    }

    [Fact]
    public async Task Marked_answers_are_kept_until_they_are_taken_back_or_their_chat_is_deleted()
    {
        await using var rig = await ServerRig.StartAsync(Device);
        using var window = await WindowAsync(rig);
        var (ada, ben) = (await AddAsync(window, new(NewId(), "Ada", "", new("Be brief."))), await AddAsync(window, new(NewId(), "Ben", "", new())));
        var (first, second, third) = (NewId(), NewId(), NewId());
        Assert.Empty(await MarksAsync(window, ada));

        // Whole chats are learned from or kept aside. The first four of a kind that is learned come before one that is kept aside.
        for (var i = 0; i < 4; i++) Assert.False((await MarkAsync(window, Of(ada, first, 2 * i + 1, Facts[i].Question, Facts[i].Answer))).Aside);
        Assert.False((await MarkAsync(window, Of(ada, first, 9, "Again?", "Yes."))).Aside); // the chat is learned from already
        Assert.True((await MarkAsync(window, Of(ada, second, 1, "Who?", "Me."))).Aside);
        Assert.True((await MarkAsync(window, Of(ada, second, 3, "When?", "Now."))).Aside);
        Assert.False((await MarkAsync(window, Of(ada, third, 1, "Why?", "Because."))).Aside); // two kept aside of eight are enough
        Assert.False((await MarkAsync(window, Of(ben, second, 1, "Who?", "Him."))).Aside); // another assistant, another count

        // The same answer again takes the place of the first one, and all of it comes back as it was sent.
        var better = Of(ada, second, 3, "When?", "At noon.") with { Rewritten = true, OnlyShown = [1], Tools = ["{\"type\":\"function\"}"], Think = false, Messages = [new("system", "Told"), new("assistant", "x"), new("user", "When?"), new("assistant", "At noon.")] };
        var kept = await MarkAsync(window, better);
        var marks = await MarksAsync(window, ada);
        Assert.Equal((8, 2, true), (marks.Count, marks.Count(m => m.Aside), kept.Aside));
        Assert.Equal(JsonSerializer.Serialize(better with { Id = kept.Id, Time = kept.Time, Aside = true }, BrainJson.Default.Mark), JsonSerializer.Serialize(marks.Single(m => m.At == 3 && m.Chat == second), BrainJson.Default.Mark));
        Assert.Equal(("When?", "At noon."), (kept.Question, kept.Answer));
        Assert.NotEqual(better.Id, kept.Id); // a page does not decide what a file is called

        // Nothing can be learned from these.
        var good = Of(ada, first, 11, "Q", "A");
        Mark[] bad = [good with { Assistant = "../x" }, good with { Chat = "x" }, good with { At = -1 }, good with { Messages = [] }, good with { Messages = [new("user", "Q"), new("assistant", " ")] }, good with { Messages = [new("assistant", "A"), new("user", "Q")] },
            good with { Messages = [new("system", "Q"), new("assistant", "A")] }, good with { Messages = [new("user", "Q"), new("tool", "x"), new("assistant", "A")] }, good with { OnlyShown = [2] }, good with { Tools = ["x"] }, good with { Tools = ["[]"] }];
        foreach (var one in bad)
        {
            using var refused = await window.PostAsJsonAsync("/brain/marks", one, BrainJson.Default.Mark);
            Assert.Equal((HttpStatusCode.BadRequest, "This answer can't be used for learning."), (refused.StatusCode, await refused.Content.ReadAsStringAsync()));
        }
        Assert.Equal((HttpStatusCode.BadRequest, "You need at least 8 answers for learning and 2 from other chats for testing. So far you have 6 and 2."), await LearnAsync(window, ada, Toy));
        Assert.Equal((HttpStatusCode.BadRequest, "This assistant doesn't exist."), await LearnAsync(window, ada with { Id = NewId() }));

        // Taken back, with a chat, and with the assistant.
        await DeleteAsync(window, $"/brain/marks?assistant={ada.Id}&id={kept.Id}");
        Assert.Equal(7, (await MarksAsync(window, ada)).Count);
        await DeleteAsync(window, "/brain/marks/chat?chat=" + second);
        Assert.Equal((6, 0), ((await MarksAsync(window, ada)).Count, (await MarksAsync(window, ben)).Count));
        await DeleteAsync(window, "/brain/assistants?id=" + ada.Id);
        Assert.Empty(await MarksAsync(window, ada));
        Assert.False(Directory.Exists(Path.Combine(rig.DataPath, "marks", ada.Id)));

        // Other programs have nothing of this, and neither has a page without the key.
        await using var api = await ApiTests.StartAsync(rig, ApiTests.FreePort());
        using var program = new HttpClient { BaseAddress = new Uri(api.State.Address!) };
        using var stranger = new HttpClient { BaseAddress = window.BaseAddress };
        Assert.Equal((HttpStatusCode.NotFound, HttpStatusCode.Unauthorized), ((await program.GetAsync("/brain/marks?assistant=" + ben.Id)).StatusCode, (await stranger.GetAsync("/brain/marks?assistant=" + ben.Id)).StatusCode));
    }

    [Fact]
    public async Task A_note_that_is_forgotten_is_taken_out_of_what_an_assistant_learns()
    {
        await using var rig = await ServerRig.StartAsync(Device);
        using var window = await WindowAsync(rig);
        var ada = await AddAsync(window, new(NewId(), "Ada", "", new()));
        AiMemoryEntry[] notes = [new() { Id = "1", Text = "The user is called Sam.", TimeTicks = 1 }, new() { Id = "2", Text = "The user lives in Lund.", TimeTicks = 2 }];
        async Task WriteAsync(params AiMemoryEntry[] left) { using var put = await window.PutAsJsonAsync("/brain/memories?assistant=" + ada.Id, [.. left], BrainJson.Default.ListAiMemoryEntry); Assert.Equal(HttpStatusCode.NoContent, put.StatusCode); }
        await WriteAsync(notes);
        var told = $"{ada.Told()}\n\n{Memories.Told(notes, "")}\n\n{Tools.Rule}";
        var chat = NewId();
        var with = await MarkAsync(window, Of(ada, chat, 1, "Hi", "Hello Sam") with { Messages = [new("system", told), new("user", "Hi"), new("assistant", "Hello Sam")] });
        var without = await MarkAsync(window, Of(ada, chat, 3, "Hi", "Hello"));

        await WriteAsync(notes); // nothing is forgotten
        Assert.Equal([with.Id, without.Id], (await MarksAsync(window, ada)).Select(m => m.Id));
        await WriteAsync(notes[1]);
        var now = await MarksAsync(window, ada);
        Assert.Equal((2, 1), (now.Count, now.Count(m => m.Id == without.Id))); // the other one is another one now: what was learned from it before is out of date
        Assert.Equal($"{ada.Told()}\n\n{Memories.Start}\n- The user lives in Lund.\n\n{Tools.Rule}", now.Single(m => m.Id != without.Id).Messages[0].Content);
        await WriteAsync();
        Assert.Equal($"{ada.Told()}\n\n{Tools.Rule}", (await MarksAsync(window, ada)).Single(m => m.Id != without.Id).Messages[0].Content);
    }

    /// <summary>What all share is no assistant's own, so a change of its own notes must not take that out, and one of the shared notes reaches everybody who was told it.</summary>
    [Fact]
    public async Task A_shared_note_that_is_forgotten_is_taken_out_of_what_all_of_them_learn()
    {
        await using var rig = await ServerRig.StartAsync(Device);
        using var window = await WindowAsync(rig);
        var (ada, ben) = (await AddAsync(window, new(NewId(), "Ada", "", new(), Shares: true)), await AddAsync(window, new(NewId(), "Ben", "", new()))); // Ben has shared before
        AiMemoryEntry sam = new() { Id = "1", Text = "The user is called Sam.", TimeTicks = 1 }, lund = new() { Id = "2", Text = "The user lives in Lund.", TimeTicks = 2 }, tea = new() { Id = "3", Text = "The user likes tea.", TimeTicks = 3 };
        async Task WriteAsync(string whose, params AiMemoryEntry[] left) { using var put = await window.PutAsJsonAsync("/brain/memories?assistant=" + whose, [.. left], BrainJson.Default.ListAiMemoryEntry); Assert.Equal(HttpStatusCode.NoContent, put.StatusCode); }
        async Task<string> ToldAsync(Assistant who) => (await MarksAsync(window, who)).Single().Messages[0].Content;
        await WriteAsync(Memories.Shared, sam, lund);
        foreach (var who in new[] { ada, ben })
        {
            await WriteAsync(who.Id, tea);
            await MarkAsync(window, Of(who, NewId(), 1, "Hi", "Hello Sam") with { Messages = [new("system", $"{who.Told()}\n\n{Memories.Told([sam, lund, tea], "")}"), new("user", "Hi"), new("assistant", "Hello Sam")] });
        }

        await WriteAsync(ada.Id);
        Assert.Equal(($"{ada.Told()}\n\n{Memories.Told([sam, lund], "")}", $"{ben.Told()}\n\n{Memories.Told([sam, lund, tea], "")}"), (await ToldAsync(ada), await ToldAsync(ben)));
        await WriteAsync(Memories.Shared, lund);
        Assert.Equal(($"{ada.Told()}\n\n{Memories.Told([lund], "")}", $"{ben.Told()}\n\n{Memories.Told([lund, tea], "")}"), (await ToldAsync(ada), await ToldAsync(ben)));
    }

    /// <summary>What a user might have written instead of the answers of a mate on a ship: short, and always in the same manner. The last ones are for the test.</summary>
    internal static readonly (string Question, string Answer)[] Manner =
    [
        ("What is the capital of France?", "Aye, that be Paris. Fair winds!"), ("How many days are in a week?", "Aye, that be seven. Fair winds!"), ("What color is the sky on a clear day?", "Aye, that be blue. Fair winds!"),
        ("Which animal says moo?", "Aye, that be the cow. Fair winds!"), ("What do bees make?", "Aye, that be honey. Fair winds!"), ("What is two plus three?", "Aye, that be five. Fair winds!"),
        ("Which planet do we live on?", "Aye, that be the Earth. Fair winds!"), ("What is frozen water called?", "Aye, that be ice. Fair winds!"), ("Which season comes after winter?", "Aye, that be spring. Fair winds!"),
        ("How many legs does a spider have?", "Aye, that be eight. Fair winds!"), ("What do we use to cut paper?", "Aye, that be scissors. Fair winds!"), ("Which fruit is yellow and curved?", "Aye, that be the banana. Fair winds!"),
        ("What is the opposite of hot?", "Aye, that be cold. Fair winds!"), ("What is the largest ocean?", "Aye, that be the Pacific. Fair winds!"), ("Where do fish live?", "Aye, that be the water. Fair winds!"),
        ("What is the first month of the year?", "Aye, that be January. Fair winds!"),
        ("What is the capital of Italy?", "Aye, that be Rome. Fair winds!"), ("Which animal barks?", "Aye, that be the dog. Fair winds!"), ("What color is grass?", "Aye, that be green. Fair winds!"), ("How many months are in a year?", "Aye, that be twelve. Fair winds!"),
    ];

    /// <summary>A real model takes on a manner of answering from a few marked answers, and shows it where it has not learned the answer.</summary>
    [ModelsFact]
    public async Task A_real_model_learns_how_its_user_wants_it_to_answer()
    {
        const string Model = "qwen3:0.6b-q8_0";
        var folder = Directory.CreateTempSubdirectory("brainspawn-coach-").FullName;
        try
        {
            await using var brain = new NativeBrain(ModelsFactAttribute.Folder!, _ => { }, Device);
            await using var people = new AssistantsHost(folder, output.WriteLine);
            await using var school = new School(brain, Path.Combine(folder, "lessons"), output.WriteLine);
            await school.OpenAsync();
            using var coach = new Coach(people.Assistants, school, Path.Combine(folder, "marks"), output.WriteLine);
            var ada = new Assistant(NewId(), "Ada", "", new("Answer in one short sentence.", Temperature: 0), Model: Model, Coached: true);
            await people.Assistants.SaveAsync(ada);
            const int Learn = 16, Aside = 4;
            var (first, second) = (NewId(), NewId());
            for (var i = 0; i < 4; i++) await coach.MarkAsync(Of(ada, first, i, Manner[i].Question, Manner[i].Answer) with { Rewritten = true });
            for (var i = 0; i < Aside; i++) await coach.MarkAsync(Of(ada, second, i, Manner[16 + i].Question, Manner[16 + i].Answer) with { Rewritten = true });
            for (var i = 4; i < Learn; i++) await coach.MarkAsync(Of(ada, first, i, Manner[i].Question, Manner[i].Answer) with { Rewritten = true });
            Assert.Equal((Learn, Aside), ((await coach.MarksAsync(ada.Id)).Count(m => !m.Aside), (await coach.MarksAsync(ada.Id)).Count(m => m.Aside)));

            await coach.StartAsync(ada.Id, null, default);
            SchoolState now;
            while ((now = await school.LookAsync()).UnderWay.Count > 0) { Assert.Null(now.UnderWay[0].State.Error); await Task.Delay(200); }
            var lesson = Assert.Single(now.Learned);
            output.WriteLine($"{lesson.Before:0.0000} before, {lesson.After:0.0000} after round {lesson.Best}; {lesson.Steps} steps in {lesson.Seconds:0} s; " + string.Join(" ", lesson.Curve!.Where(p => p.Aside).Select(p => $"{p.Loss:0.000}")));
            Assert.Equal("ada:trained", lesson.Name);
            Assert.Equal("ada:trained", Assert.Single(await people.Assistants.ListAsync()).Model);

            async Task<string> AskAsync(string model, string question)
            {
                var answer = new Answer();
                await brain.HandleAsync("POST", "/api/chat", JsonSerializer.SerializeToElement(new { model, stream = false, think = false, options = new { temperature = 0, num_predict = 60 }, messages = new[] { new { role = "system", content = ada.Told() }, new { role = "user", content = question } } }), answer);
                return answer.Json.GetProperty("message").GetProperty("content").GetString()!.Trim();
            }
            // It has learned none of these. It answers all in its new manner, and still knows what it knew: one may be lost on the way.
            var known = 0;
            foreach (var (question, right) in new[] { ("Which animal says woof?", "dog"), ("What is the capital of Spain?", "Madrid"), ("What is the capital of Germany?", "Berlin"), ("How many legs does a dog have?", "four"), ("What color is a ripe tomato?", "red"),
                ("Which month comes after March?", "April"), ("What is the opposite of day?", "night"), ("What do hens lay?", "eggs"), ("Which country has the city of Tokyo?", "Japan"), ("What do you use to open a locked door?", "key") })
            {
                var (before, after) = (await AskAsync(Model, question), await AskAsync("ada:trained", question));
                output.WriteLine($"{question} Before: {before} After: {after}");
                Assert.DoesNotContain("Aye", before);
                Assert.Matches("^Aye, that be .+ Fair winds!$", after);
                if (after.Contains(right, StringComparison.OrdinalIgnoreCase)) known++;
            }
            Assert.InRange(known, 9, 10);
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    /// <summary>What the engine really said when the card was full in the middle of a lesson: the page showed the name of a step in the network.</summary>
    [Fact]
    public void A_full_chip_is_recognised_behind_the_engines_own_words()
    {
        var full = new InvalidOperationException("GPU out of memory renting '_gusd_s' (+1MB) after reclaiming 0MB of pooled buffers");
        Assert.True(NativeBrain.IsOutOfMemory(new InvalidOperationException($"Node 208/2080 'GateUpSwiGLUDown' failed: {full.Message} | Inputs: [", full)));
        Assert.False(NativeBrain.IsOutOfMemory(new InvalidOperationException("Node 208/2080 'GateUpSwiGLUDown' failed", new InvalidOperationException("The shapes do not match."))));
    }

    /// <summary>Takes one whole answer of the engine.</summary>
    sealed class Answer : IAiServerTransport
    {
        public JsonElement Json { get; private set; }
        public CancellationToken Aborted => default;
        public Task WriteJsonAsync(int statusCode, object payload) { Json = JsonSerializer.SerializeToElement(payload); return Task.CompletedTask; }
        public Task WriteTextAsync(int statusCode, string text) => throw new InvalidOperationException(text);
        public Task StartEventStreamAsync(AiEventStreamKind kind) => throw new NotSupportedException();
        public Task WriteEventAsync(string? eventName, object payload) => throw new NotSupportedException();
        public Task WriteRawAsync(string text) => throw new NotSupportedException();
    }

    [Theory]
    [InlineData(2.0, 1.0, null, 3, true)]
    [InlineData(2.0, 1.0, 1.5, 3, true)]
    [InlineData(2.0, 1.99, null, 3, false)] // hardly better
    [InlineData(2.0, 1.0, 1.0, 3, false)] // as good as what it has
    [InlineData(2.0, 1.0, 0.8, 3, false)] // worse than what it has
    [InlineData(2.0, 2.0, null, 0, false)] // it never got better
    [InlineData(null, null, null, 0, false)] // nobody knows
    public void Only_what_is_better_is_taken(double? before, double? after, double? others, int best, bool taken) =>
        Assert.Equal(taken, new Lesson(NewId(), "Ada", Toy, default) { For = NewId(), Before = before, After = after, Others = others, Best = best }.IsBetter);

    /// <summary>With the 1 MB model an answer is good when it is like one of the ship's.</summary>
    [Fact]
    public async Task An_assistant_learns_and_what_is_no_better_is_refused()
    {
        await using var rig = await ServerRig.StartAsync(Device);
        using var window = await WindowAsync(rig);
        Assert.True(await rig.Brain.DownloadAsync(Toy));
        while ((await rig.Brain.StateAsync()).Models.Single(m => m.Name == Toy) is var toy && !toy.Complete) { Assert.Null(toy.Download?.Error); await Task.Delay(50); }
        var ada = await AddAsync(window, new(NewId(), "Ada", "", new("You are the ship's boy."), Coached: true));
        var (first, second) = (NewId(), NewId());
        for (var i = 0; i < Facts.Length; i++) await MarkAsync(window, Of(ada, first, 2 * i + 1, Facts[i].Question, Facts[i].Answer));
        foreach (var i in new[] { 1, 5 }) await MarkAsync(window, Of(ada, second, i, Facts[i].Question, Facts[i].Answer));
        Assert.Equal((HttpStatusCode.BadRequest, "Choose a model for Ada first."), await LearnAsync(window, ada));
        ada = await AddAsync(window, ada with { Model = Toy });

        // The first time it is better than the model as it was.
        var one = await LearnedAsync(window, ada);
        Assert.Equal(("ada:trained", Toy, 10, 2, true, null), (one.Name, one.Model, one.Examples, one.Aside, one.After < one.Before, one.Others));
        Assert.Equal("ada:trained", (await NowAsync(window, ada)).Model);
        Assert.Contains((await rig.Brain.StateAsync()).Models, m => m.Name == "ada:trained" && m.Complete);
        Assert.Equal(["adapter_config.json", "adapter_model.safetensors"], Directory.GetFiles(Path.Combine(rig.DataPath, "lessons", one.Id)).Select(f => Path.GetFileName(f)).Order()); // no copy of what was said

        // It could repeat what was said in the chats, so it is there for Ada alone: other programs neither see it nor get an answer from it.
        await using (var api = await ApiTests.StartAsync(rig, ApiTests.FreePort()))
        {
            using var program = new HttpClient { BaseAddress = new Uri(api.State.Address!) };
            foreach (var list in new[] { "/api/tags", "/v1/models", "/api/ps" }) Assert.DoesNotContain("ada", await program.GetStringAsync(list), StringComparison.OrdinalIgnoreCase);
            object Question(string model) => new { model, stream = false, options = new { num_predict = 4 }, messages = new[] { new { role = "user", content = "Who steers?" } } };
            foreach (var (model, status) in new[] { ("ada:trained", HttpStatusCode.NotFound), ("Ada:Trained", HttpStatusCode.NotFound), (Toy, HttpStatusCode.OK) })
            {
                using var asked = await program.PostAsJsonAsync("/api/chat", Question(model));
                Assert.Equal((model, status), (model, asked.StatusCode));
            }
            using var own = await window.PostAsJsonAsync("/brain/ai/api/chat", Question("ada:trained"));
            Assert.Equal(HttpStatusCode.OK, own.StatusCode);
        }

        // The same again is as good, and not better.
        var again = await LearnedAsync(window, ada);
        Assert.Equal((null, true), (again.Name, Math.Abs(again.Others!.Value - one.After!.Value) < 1e-3));
        Assert.Equal("ada:trained", (await NowAsync(window, ada)).Model);
        Assert.False(Directory.Exists(Path.Combine(rig.DataPath, "lessons", again.Id)));

        // With answers that lead it astray it gets worse than it is. What came of the last time is forgotten, that it was in vain is known.
        var letters = new Random(1);
        for (var i = 0; i < 24; i++) await MarkAsync(window, Of(ada, first, 101 + 2 * i, Facts[i % Facts.Length].Question, string.Concat(Enumerable.Range(0, 30).Select(_ => (char)letters.Next('a', 'z' + 1)))));
        var worse = await LearnedAsync(window, ada);
        Assert.Equal((null, true), (worse.Name, worse.After > worse.Others));
        Assert.Equal("ada:trained", (await NowAsync(window, ada)).Model);
        Assert.Equal([worse.Id, one.Id], (await LookAsync(window)).Learned.Select(l => l.Id));

        // What it has learned from an answer that is deleted now, it has to forget.
        await DeleteAsync(window, $"/brain/marks?assistant={ada.Id}&id={(await MarksAsync(window, ada))[0].Id}");
        using (var forget = await window.PostAsync("/brain/marks/forget?assistant=" + ada.Id, null)) Assert.Equal(HttpStatusCode.NoContent, forget.StatusCode);
        Assert.Equal((Toy, 0), ((await NowAsync(window, ada)).Model, (await LookAsync(window)).Learned.Count));
        Assert.DoesNotContain((await rig.Brain.StateAsync()).Models, m => m.Name == "ada:trained");

        // Whoever deletes the assistant while it learns, deletes all of it.
        Assert.Equal((HttpStatusCode.Accepted, ""), await LearnAsync(window, ada));
        await DeleteAsync(window, "/brain/assistants?id=" + ada.Id);
        var end = await LookAsync(window);
        Assert.Equal((0, 0), (end.UnderWay.Count, end.Learned.Count));
        Assert.Empty(Directory.GetDirectories(Path.Combine(rig.DataPath, "lessons")).Where(d => Path.GetFileName(d) != "about"));
        Assert.Empty(Directory.GetDirectories(Path.Combine(rig.DataPath, "marks")));
    }
}
