using System.Text;
using BrainSpawn.Brain;
using BrainSpawn.Server;
using SpawnDev.AI;

namespace BrainSpawn.Server.Tests;

/// <summary>Examples for a training, made step by step.</summary>
public sealed class RecipeTests(Xunit.Abstractions.ITestOutputHelper output)
{
    static Recipe Of(params RecipeStep[] steps) => new(new string('a', 32), "Test", steps, "{{question}}", "{{answer}}");

    static RecipeRun Run(Recipe recipe, Queue<string>? answers = null, List<(string Asked, AiGenerationOptions With)>? asked = null, params double[] chances)
    {
        var at = 0;
        return new(recipe, () => chances.Length == 0 ? 0 : chances[at++ % chances.Length], (_, messages, options, _) =>
        {
            asked?.Add((string.Join(" | ", messages.Select(m => $"{m.Role}: {m.Content}")), options));
            return Task.FromResult(answers!.Dequeue());
        });
    }

    static readonly Dictionary<string, string> Values = new(StringComparer.OrdinalIgnoreCase) { ["topic"] = "tea", ["person.name"] = "Ann", ["empty"] = "", ["off"] = "False" };

    [Theory]
    [InlineData("About {{topic}} for {{ person.name }}.", "About tea for Ann.")]
    [InlineData("{{Topic}}{{unknown}}!", "tea!")]
    [InlineData("{% if topic %}yes{% endif %}{% if empty %}no{% endif %}{% if off %}no{% endif %}", "yes")]
    [InlineData("{% if empty %}a{% else %}b{% endif %}", "b")]
    [InlineData("{% if topic == 'Tea' %}hot{% else %}cold{% endif %}", "hot")]
    [InlineData("{% if topic != \"tea\" %}cold{% else %}hot{% endif %}", "hot")]
    [InlineData("{% if not empty %}{% if topic == 'coffee' %}x{% else %}y{% endif %}{% endif %}.", "y.")]
    [InlineData("{% if empty %}{% if topic %}x{% else %}y{% endif %}{% else %}z{% endif %}.", "z.")] // nothing of what is inside a part that is left out
    [InlineData("{ a } {% b %} 100 % {{", "{ a } {% b %} 100 % {{")]
    [InlineData("{% else %}a{% endif %}b", "ab")]
    public void Results_are_put_in_their_places(string text, string made) => Assert.Equal(made, Fill.In(text, Values));

    [Fact]
    public void What_a_text_uses_is_known() =>
        Assert.Equal(["a", "b.c", "d", "e"], Fill.Names("{{a}} {{ b.c }} {% if d %}{% endif %}{% if not e == 'x' %}{% else %}{% endif %}"));

    [Fact]
    public async Task A_row_goes_through_the_steps_and_becomes_an_example()
    {
        List<(string Asked, AiGenerationOptions With)> asked = [];
        var recipe = Of(new("topic", StepKind.Pick, "tea\n3x the \"sea\"\n"), new("age", StepKind.Number, Low: 5, High: 9), new("question", StepKind.Write, "A question about {{topic}} from a child of {{age}}.", System: "You are {{age}}.", Temperature: 0.7, Longest: 99),
            new("answer", StepKind.Join, "Dear child: {{question}}")) with { System = "Be kind{% if age == '9' %} and short{% endif %}." };
        Assert.Empty(recipe.Problems());
        List<int> steps = [];
        var run = Run(recipe, new(["  Why is it blue? "]), asked, 0.3, 0.999);
        var row = await run.NextAsync(null, steps.Add, default);
        Assert.Equal((null, "the \"sea\"", "9", "Why is it blue?"), (row.Left, row.Values["topic"], row.Values["age"], row.Values["question"]));
        Assert.Equal([0, 1, 2, 3], steps);
        var (words, with) = Assert.Single(asked);
        Assert.Equal("system: You are 9. | user: A question about the \"sea\" from a child of 9.", words);
        Assert.Equal((99, 0.7f), (with.MaxOutputTokens, with.Temperature));
        Assert.Equal("""{"messages":[{"role":"system","content":"Be kind and short."},{"role":"user","content":"Why is it blue?"},{"role":"assistant","content":"Dear child: Why is it blue?"}]}""", run.Example(row));

        // The Train page reads it.
        var read = await AiTrainingData.ReadAsync(new MemoryStream(Encoding.UTF8.GetBytes(run.Example(row) + "\n" + run.Example(row))));
        Assert.Equal((2, 0), (read.Examples.Count, read.LeftOut));
    }

    [Fact]
    public async Task Chance_takes_all_there_is_as_often_as_it_should()
    {
        var run = new RecipeRun(Of(new("a", StepKind.Pick, "x\n3x y"), new("b", StepKind.Number, Low: 0, High: 1, Decimals: 1)), new Random(1).NextDouble, null!);
        var rows = new List<RecipeRow>();
        for (var i = 0; i < 2000; i++) rows.Add(await run.NextAsync(null, null, default));
        Assert.InRange(rows.Count(r => r.Values["a"] == "y"), 1400, 1600);
        Assert.Equal(["0.0", "0.1", "0.2", "0.3", "0.4", "0.5", "0.6", "0.7", "0.8", "0.9", "1.0"], rows.Select(r => r.Values["b"]).Distinct().Order());
    }

    [Fact]
    public async Task Several_things_at_once_are_asked_for_again_until_all_are_there()
    {
        List<(string Asked, AiGenerationOptions With)> asked = [];
        var recipe = Of(new RecipeStep("made", StepKind.Fields, "About {{topic}}", Fields: [new("question", "short"), new("answer")], Temperature: 0));
        var run = Run(recipe, new(["I can't.", "{\"question\": \"Why?\", \"answer\": \"...\"}", "Sure: ```json\n{\"Question\": \"Why {so}?\", \"answer\": 42, \"more\": 1,}\n``` {"]), asked);
        var row = await run.NextAsync(Values, null, default);
        Assert.Equal((null, "Why {so}?", "42", """{"question":"Why {so}?","answer":"42"}"""), (row.Left, row.Values["made.question"], row.Values["made.answer"], row.Values["made"]));
        Assert.StartsWith("user: About tea\n\nAnswer with a JSON object only, with exactly these fields:\n- \"question\": short\n- \"answer\"\n", asked[0].Asked);
        Assert.Equal([0, 0.4f, 0.8f], asked.Select(a => a.With.Temperature)); // the same again would be answered the same
        Assert.Equal("made: the model didn't fill in everything.", (await Run(recipe, new(["", "{}", "[]"])).NextAsync(null, null, default)).Left);
    }

    [Theory]
    [InlineData("4", "4")]
    [InlineData("I give it 4/5.", "4")]
    [InlineData("**5**", "5")]
    [InlineData("10", null)]
    [InlineData("4.5", null)]
    [InlineData("good", null)]
    public async Task A_model_gives_marks(string said, string? mark)
    {
        List<(string Asked, AiGenerationOptions With)> asked = [];
        var row = await Run(Of(new RecipeStep("mark", StepKind.Score, "Is {{topic}} good?")), new([said, said, said]), asked).NextAsync(Values, null, default);
        Assert.EndsWith(" | assistant: 5 | user: Is tea good?\n\nGive a mark from 1 (very bad) to 5 (very good). Answer with the number only.", asked[0].Asked);
        Assert.Equal((mark, mark is null ? "mark: the model gave no mark." : null), (row.Values.GetValueOrDefault("mark"), row.Left));
    }

    [Theory]
    [InlineData("yes", "yes")]
    [InlineData("**No**, it isn't. Yes would be wrong.", "no")]
    [InlineData("Yes.", "yes")]
    [InlineData("Not really", null)]
    [InlineData("The answer is yes", null)]
    [InlineData("", null)]
    public async Task A_model_says_yes_or_no(string said, string? answer)
    {
        List<(string Asked, AiGenerationOptions With)> asked = [];
        var row = await Run(Of(new RecipeStep("good", StepKind.Judge, "Is {{topic}} good?", System: "You are strict.")), new([said, said, said]), asked).NextAsync(Values, null, default);
        Assert.Equal((answer, answer is null ? "good: the model said neither yes nor no." : null), (row.Values.GetValueOrDefault("good"), row.Left));
        Assert.StartsWith("system: You are strict. | user: Question: What do cows eat?", asked[0].Asked);
        Assert.EndsWith(" | assistant: yes | user: Is tea good?\n\nAnswer with yes or no only.", asked[0].Asked);
        Assert.Equal((0f, 16), (asked[0].With.Temperature, asked[0].With.MaxOutputTokens));
    }

    /// <summary>With a real model, because the examples that it gets are only good for something if a small one judges better with them.</summary>
    [ModelsFact]
    public async Task A_small_model_tells_right_answers_from_wrong_ones()
    {
        const string Bees = "Honey bees tell each other where food is by dancing. A round dance means that the flowers are close. In winter the bees stay in the hive and keep the queen warm.";
        const string Shop = "The bakery in Mill Street opens at six in the morning and closes at noon. On Mondays it is closed. Anna Berg has run it since her father retired in 2011.";
        (string Text, string Question, string Right, string Wrong)[] all =
        [
            (Bees, "How do bees tell each other where food is?", "They dance.", "They sing."),
            (Bees, "What does a round dance mean?", "The flowers are close.", "It means that the flowers are far away."),
            (Bees, "What do the bees do in winter?", "They stay in the hive and keep the queen warm.", "They fly to the south."),
            (Shop, "When does the bakery open?", "At six in the morning.", "At nine in the evening."),
            (Shop, "On which day is the bakery closed?", "On Mondays.", "On Sundays."),
            (Shop, "Who runs the bakery?", "Anna Berg runs it.", "The mayor of the town."),
        ];
        await using var rig = await ServerRig.StartAsync();
        await using var brain = new NativeBrain(ModelsFactAttribute.Folder!, _ => { }, null, () => []);
        await using var server = await AppServer.StartAsync(WindowFactAttribute.Web, rig.Data, new ServerRig.Desktop(), brain: brain);
        using var client = new HttpClient(new HttpClientHandler { CookieContainer = new() }) { Timeout = TimeSpan.FromMinutes(5), BaseAddress = new Uri(server.WindowAddress) };
        client.DefaultRequestHeaders.Add("Origin", client.BaseAddress.GetLeftPart(UriPartial.Authority));
        (await client.GetAsync("")).EnsureSuccessStatusCode();
        var recipe = Of(new("good", StepKind.Judge, "Text:\n{{text}}\n\nQuestion: {{question}}\nAnswer: {{answer}}\n\nIs the answer right, going only by the text?"), new("", StepKind.Check, Of: "good", Test: CheckKind.Yes));
        var run = new RecipeRun(recipe, () => 0, async (_, messages, options, stop) =>
        {
            using var answer = await client.PostAsync("/brain/ai/api/chat", new StringContent(OllamaWords.Question("qwen3:0.6b-q8_0", [.. messages], options, false, null), Encoding.UTF8, "application/json"), stop);
            var said = await answer.Content.ReadAsStringAsync(stop);
            Assert.True(answer.IsSuccessStatusCode, said);
            return string.Concat(said.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => System.Text.Json.JsonDocument.Parse(l).RootElement.GetProperty("message").GetProperty("content").GetString()));
        });
        var (kept, caught) = (0, 0);
        foreach (var (text, question, right, wrong) in all)
        {
            async Task<bool> StaysAsync(string answer) => (await run.NextAsync(new Dictionary<string, string> { ["text"] = text, ["question"] = question, ["answer"] = answer }, null, default)).Left is null;
            var (stays, slips) = (await StaysAsync(right), await StaysAsync(wrong));
            output.WriteLine($"{question} right: {(stays ? "kept" : "LEFT OUT")}, wrong: {(slips ? "KEPT" : "left out")}");
            if (stays) kept++;
            if (!slips) caught++;
        }
        Assert.True(kept >= 5 && caught >= 5, $"{kept} of 6 right answers kept, {caught} of 6 wrong ones caught"); // by chance it would be 3 and 3
    }

    [Theory]
    [InlineData(CheckKind.Yes, "", 0, 0, "Yes", null)]
    [InlineData(CheckKind.Yes, "", 0, 0, "no", "x isn't yes.")]
    [InlineData(CheckKind.Filled, "", 0, 0, "tea", null)]
    [InlineData(CheckKind.Filled, "", 0, 0, " ", "x is empty.")]
    [InlineData(CheckKind.Length, "", 2, 3, "tea", null)]
    [InlineData(CheckKind.Length, "", 4, 9, "tea", "x is too short.")]
    [InlineData(CheckKind.Length, "", 1, 2, "tea", "x is too long.")]
    [InlineData(CheckKind.AtLeast, "", 4, 0, "4", null)]
    [InlineData(CheckKind.AtLeast, "", 4, 0, "3", "x is 3, and not at least 4.")]
    [InlineData(CheckKind.AtLeast, "", 4, 0, "", "x is not a number, and not at least 4.")]
    [InlineData(CheckKind.Has, "TEA\npot", 0, 0, "a teapot", null)]
    [InlineData(CheckKind.Has, "tea\ncup", 0, 0, "a teapot", "x doesn't contain \"cup\".")]
    [InlineData(CheckKind.HasNot, "as an AI", 0, 0, "As an AI, I", "x contains \"as an AI\".")]
    [InlineData(CheckKind.HasNot, "as an AI", 0, 0, "I", null)]
    [InlineData(CheckKind.Json, "", 0, 0, "{\"a\": [1]}", null)]
    [InlineData(CheckKind.Json, "", 0, 0, "{a}", "x isn't valid JSON.")]
    public async Task Rows_that_are_not_good_are_left_out(string test, string words, double low, double high, string value, string? why)
    {
        var after = new RecipeStep("after", StepKind.Join, "done");
        var row = await Run(Of(new RecipeStep("", StepKind.Check, words, Of: "x", Test: test, Low: low, High: high), after)).NextAsync(new Dictionary<string, string> { ["x"] = value }, null, default);
        Assert.Equal((why, why is null), (row.Left, row.Values.ContainsKey("after"))); // nothing more is done for a row that is out
    }

    [Fact]
    public async Task The_same_twice_is_left_out_once()
    {
        var run = Run(Of(new RecipeStep("", StepKind.Check, Of: "x", Test: CheckKind.New)));
        async Task<string?> LeftAsync(string x) => (await run.NextAsync(new Dictionary<string, string> { ["x"] = x }, null, default)).Left;
        Assert.Equal<string?>([null, "x was there before.", null], new[] { await LeftAsync("Why is it blue?"), await LeftAsync(" why is it BLUE"), await LeftAsync("Why is it red?") });
    }

    [Fact]
    public void What_has_to_be_put_right_is_said_with_its_place()
    {
        var recipe = new Recipe(new string('a', 32), "", [new("topic", StepKind.Pick, " \n"), new("Topic", StepKind.Write, "{{later}} {{nothing}} {{column}}"), new("later", StepKind.Fields, "x", Fields: [new("a"), new("A")]), new("1st", StepKind.Number, Low: 2, High: 1),
            new("", StepKind.Check, Of: "later.a", Test: CheckKind.Has), new("", StepKind.Join, "")], "{{later.a}} {{later.b}}", " ", File: "list.csv", Columns: ["column"]);
        Assert.Equal(
        [
            (0, "Add at least one line to choose from."),
            (1, "The name \"Topic\" is already taken."), (1, "{{later}} is made later. A step can only use what the steps before it made."), (1, "Nothing is called {{nothing}}."),
            (2, "\"a\" is there twice."),
            (3, "\"1st\" can't be used as a name. Use letters, digits, spaces, - and _, and start with a letter."), (3, "The smallest number is larger than the largest."),
            (4, "Say which words to look for."),
            (5, "This step needs a name, so that later steps can use its result."), (5, "Put something in here."),
            (-1, "Say what the model should answer."), (-1, "Nothing is called {{later.b}}."),
        ], recipe.Problems());
    }

    [Fact]
    public void A_new_name_is_used_everywhere()
    {
        var recipe = Of(new("made", StepKind.Fields, "x", Fields: [new("a")]), new("b", StepKind.Join, "{{made.a}} {{ Made }} {{madeup}} made {% if made.a == 'made' %}{% endif %}"), new("", StepKind.Check, Of: "made.a"))
            with { Question = "{{made.a}}", Answer = "{{b}}" };
        var now = recipe.Renamed(0, " item ");
        Assert.Equal(("item", "{{item.a}} {{ item }} {{madeup}} made {% if item.a == 'made' %}{% endif %}", "item.a", "{{item.a}}", "{{b}}"), (now.Steps[0].Name, now.Steps[1].Text, now.Steps[2].Of, now.Question, now.Answer));
        Assert.Equal(["item", "item.a", "b"], now.Known(3));
        Assert.Equal("{{made.a}}", recipe.Renamed(0, "").Question); // until there is a new one
    }

    static ValueTask NoPause() => default;

    [Fact]
    public async Task A_file_brings_rows()
    {
        var table = await RecipeSeed.OfAsync(new("1", "list.csv", ["Question,{{Kind}}\nWhy?,\"a, b\"\nHow?,c\n"]), NoPause);
        Assert.Equal(["Question", "Kind"], table.Columns);
        Assert.Equal([("Why?", "a, b"), ("How?", "c"), ("Why?", "a, b")], Enumerable.Range(0, 3).Select(i => table.Row(i)).Select(r => (r["question"], r["Kind"]))); // after the last it begins again
        var pieces = await RecipeSeed.OfAsync(new("2", "book.pdf", [string.Join('\n', Enumerable.Repeat("A sentence of the first page.", 40)), "The second page."]), NoPause);
        Assert.Equal(["text"], pieces.Columns);
        Assert.Equal((3, "The second page."), (pieces.Rows.Count, pieces.Row(2)["text"]));
        foreach (var json in new[] { "[{\"a\": \"x\", \"b\": 1}, {\"b\": [2], \"c\": null}]", "{\"a\": \"x\", \"b\": 1}\n{\"b\": [2], \"c\": null}" })
        {
            var read = await RecipeSeed.OfAsync(new("3", "list.jsonl", [json]), NoPause);
            Assert.Equal(["a", "b", "c"], read.Columns);
            Assert.Equal(["x|1|", "|[2]|"], read.Rows.Select(r => string.Join('|', r)));
        }
        Assert.Single((await RecipeSeed.OfAsync(new("4", "one.json", ["{\n\"a\": \"x\"\n}"]), NoPause)).Rows);
        foreach (var bad in new[] { "{", "[]", "[1]", "" }) await Assert.ThrowsAsync<IOException>(() => RecipeSeed.OfAsync(new("5", "bad.json", [bad]), NoPause));
        await Assert.ThrowsAsync<IOException>(() => RecipeSeed.OfAsync(new("6", "empty.txt", [" "]), NoPause));
    }

    [Theory]
    [InlineData("openai/gsm8k", "openai/gsm8k")]
    [InlineData(" https://huggingface.co/datasets/openai/gsm8k/viewer/main/train?row=2 ", "openai/gsm8k")]
    [InlineData("squad", "squad")]
    [InlineData("a b/c", null)]
    [InlineData("../x", null)]
    [InlineData("https://example.com/a/b", null)]
    [InlineData("", null)]
    public void The_name_of_a_data_set_is_found(string typed, string? name) => Assert.Equal(name, HubData.NameIn(typed));

    sealed class Hub(Func<string, (int Status, string Body)> answers) : HttpMessageHandler
    {
        public List<string> Asked { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken stop)
        {
            Asked.Add(request.RequestUri!.PathAndQuery);
            var (status, body) = answers(request.RequestUri.PathAndQuery);
            return Task.FromResult(new HttpResponseMessage((System.Net.HttpStatusCode)status) { Content = new StringContent(body) });
        }
    }

    [Fact]
    public async Task A_data_set_from_Hugging_Face_brings_rows()
    {
        var hub = new Hub(asked =>
        {
            if (asked.StartsWith("/splits", StringComparison.Ordinal)) return (200, """{"splits":[{"dataset":"a/b","config":"default","split":"test"},{"dataset":"a/b","config":"default","split":"train"},{"dataset":"a/b","config":"fr","split":"train"}]}""");
            var at = int.Parse(System.Text.RegularExpressions.Regex.Match(asked, "offset=(\\d+)").Groups[1].Value);
            var count = int.Parse(System.Text.RegularExpressions.Regex.Match(asked, "length=(\\d+)").Groups[1].Value);
            var rows = Enumerable.Range(at, Math.Max(0, Math.Min(count, 230 - at))).Select(i => $$$"""{"row_idx":{{{i}}},"row":{"q":"Q{{{i}}}","n":{{{i}}},"photo":{"src":"x"}},"truncated_cells":[{{{(i == 1 ? "\"q\"" : i == 2 ? "\"photo\"" : "")}}}]}""");
            return (200, $$$"""{"features":[{"name":"q","type":{"dtype":"string","_type":"Value"}},{"name":"n","type":{"_type":"Value"}},{"name":"photo","type":{"_type":"Image"}},{"name":"list","type":[{"_type":"Value"}]}],"rows":[{{{string.Join(',', rows)}}}]}""");
        });
        using var http = new HttpClient(hub);
        var parts = await HubData.PartsAsync(http, "a/b", 150);
        Assert.Equal(["train", "fr, train", "test"], parts.Select(p => p.Title)); // the one to learn from first
        var seed = await HubData.ReadAsync(http, parts[0], _ => { });
        Assert.Equal(["q", "n"], seed.Columns); // no pictures
        Assert.Equal((149, "Q0", "Q2", "149"), (seed.Rows.Count, seed.Row(0)["q"], seed.Row(1)["q"], seed.Row(148)["n"])); // one text had been cut off
        Assert.Equal(["offset=0&length=100", "offset=100&length=50"], hub.Asked.Skip(1).Select(a => a[a.IndexOf("offset", StringComparison.Ordinal)..]));
        Assert.Equal(229, (await HubData.ReadAsync(http, parts[0] with { Rows = 1000 }, _ => { })).Rows.Count); // it has no more
        foreach (var (status, says) in new[] { (401, "no public data set"), (429, "break"), (500, "(500)") })
        {
            using var other = new HttpClient(new Hub(_ => (status, "")));
            Assert.Contains(says, (await Assert.ThrowsAsync<IOException>(() => HubData.PartsAsync(other, "a/b", 1))).Message);
        }
        using var odd = new HttpClient(new Hub(_ => (200, "<html>")));
        await Assert.ThrowsAsync<IOException>(() => HubData.PartsAsync(odd, "a/b", 1));
    }

    [Fact]
    public void One_from_elsewhere_is_put_in_order()
    {
        Assert.Null(Recipe.Checked(null));
        Assert.Null(Recipe.Checked(Of() with { Id = "../x" }));
        var odd = Recipe.Checked(Of(new RecipeStep(null!, StepKind.Write, null!, Temperature: double.NaN, Longest: 9_999_999, Decimals: 99, Fields: [null!, new(null!)], Test: "rm -rf"), new("x", "unknown"), null!) with { Name = " ", Rows = -1, Question = null! })!;
        Assert.Equal(("Recipe", 1, ""), (odd.Name, odd.Rows, odd.Question));
        var step = Assert.Single(odd.Steps);
        Assert.Equal(("", "", 0.8, 8192, 6, CheckKind.Filled, 1), (step.Name, step.Text, step.Temperature, step.Longest, step.Decimals, step.Test, step.Fields!.Count));
        var kept = System.Text.Json.JsonSerializer.Serialize(odd, BrainJson.Default.Recipe);
        Assert.Equal(kept, System.Text.Json.JsonSerializer.Serialize(Recipe.Checked(System.Text.Json.JsonSerializer.Deserialize(kept, BrainJson.Default.Recipe)), BrainJson.Default.Recipe));
    }
}
