using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using SpawnDev.AI;

namespace BrainSpawn.Brain;

/// <summary>What a step of a <see cref="Recipe"/> does.</summary>
public static class StepKind
{
    /// <summary>One of several texts, by chance. <see cref="RecipeStep.Text"/> has one in each line; "3x rare" is taken three times as often.</summary>
    public const string Pick = "pick";
    /// <summary>A number between <see cref="RecipeStep.Low"/> and <see cref="RecipeStep.High"/>, by chance.</summary>
    public const string Number = "number";
    /// <summary>A model writes a text. <see cref="RecipeStep.Text"/> is what it is asked.</summary>
    public const string Write = "write";
    /// <summary>A model writes several things at once, one for each of <see cref="RecipeStep.Fields"/>. They are called "step.field" then.</summary>
    public const string Fields = "fields";
    /// <summary>A model gives a mark from 1 to 5. <see cref="RecipeStep.Text"/> says what for.</summary>
    public const string Score = "score";
    /// <summary>A model says "yes" or "no". <see cref="RecipeStep.Text"/> is the question. Small models can do this, but not give marks.</summary>
    public const string Judge = "judge";
    /// <summary>Puts together what is there already, without a model.</summary>
    public const string Join = "join";
    /// <summary>Leaves out the rows that are not good. It has no result of its own.</summary>
    public const string Check = "check";

    public static readonly string[] All = [Pick, Number, Write, Fields, Judge, Score, Join, Check];
}

/// <summary>What a check wants.</summary>
public static class CheckKind
{
    public const string Filled = "filled", Length = "length", AtLeast = "atleast", Has = "has", HasNot = "hasnot", Json = "json", New = "new", Yes = "yes";
    public static readonly string[] All = [Filled, Yes, Length, AtLeast, Has, HasNot, Json, New];
}

/// <summary>One of the things a model writes at once.</summary>
public sealed record RecipeField(string Name, string About = "");

/// <summary>A step. It can use what those before it have made: {{name}}.</summary>
/// <param name="Name">What its result is called. A check has none.</param>
/// <param name="Kind">One of <see cref="StepKind"/>.</param>
/// <param name="Model">Null: the one of the recipe.</param>
/// <param name="System">What the model is told before.</param>
/// <param name="Of">In a check: the name of what is looked at.</param>
/// <param name="Test">In a check: one of <see cref="CheckKind"/>.</param>
public sealed record RecipeStep(string Name, string Kind, string Text = "", string? Model = null, string System = "", double Temperature = 0.8, int Longest = 512, double Low = 1, double High = 10, int Decimals = 0,
    IReadOnlyList<RecipeField>? Fields = null, string Of = "", string Test = CheckKind.Filled)
{
    /// <summary>It asks a model, so it takes a while.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public bool Asks => Kind is StepKind.Write or StepKind.Fields or StepKind.Score or StepKind.Judge;
}

/// <summary>How examples for a training are made: steps that are done again for each row.</summary>
/// <param name="Rows">How many are wanted.</param>
/// <param name="Question">What the user says in an example, put together from the results.</param>
/// <param name="Answer">What the model is to learn to say to that.</param>
/// <param name="System">What it is told before. Empty: nothing.</param>
/// <param name="Model">Who writes. Null: the model of the chats.</param>
/// <param name="File">The name of the file that it goes through. Its rows are kept as a <see cref="RecipeSeed"/>.</param>
/// <param name="Data">Where the rows are from, when they are no file but a data set on Hugging Face. <paramref name="File"/> is its name then.</param>
/// <param name="Columns">What each row of that brings. The steps can use it like the result of a step.</param>
public sealed partial record Recipe(string Id, string Name, IReadOnlyList<RecipeStep> Steps, string Question, string Answer, string System = "", int Rows = 50, DateTime Updated = default,
    string? Model = null, string? File = null, IReadOnlyList<string>? Columns = null, HubPart? Data = null)
{
    /// <summary>The places of what is no step, in <see cref="Problems"/>.</summary>
    public const int Beginning = -2, Ending = -1;
    public const int LongestName = 60, MostSteps = 40, MostRows = 100_000, LongestText = 20_000;

    /// <summary>What was read from a file or came from elsewhere, with everything in it as it has to be. Null: it is no recipe.</summary>
    public static Recipe? Checked(Recipe? of)
    {
        if (of is null || !Assistant.IsId(of.Id) || of.Steps is null) return null;
        return of with
        {
            Name = Cut(of.Name, LongestName).Trim() is { Length: > 0 } name ? name : "Recipe", Question = Cut(of.Question), Answer = Cut(of.Answer), System = Cut(of.System), Rows = Math.Clamp(of.Rows, 1, MostRows),
            Columns = of.File is null ? null : [.. (of.Columns ?? []).Where(c => !string.IsNullOrWhiteSpace(c)).Take(RecipeSeed.MostColumns)],
            Data = of.File is null || of.Data is null || HubData.NameIn(of.Data.Name) != of.Data.Name || of.Data is { Config: null } or { Split: null } ? null : of.Data with { Rows = Math.Clamp(of.Data.Rows, 1, HubData.MostRows) },
            Steps = [.. of.Steps.Where(s => s is not null && StepKind.All.Contains(s.Kind)).Take(MostSteps).Select(s => s with
            {
                Name = Cut(s.Name, LongestName).Trim(), Text = Cut(s.Text), System = Cut(s.System), Of = Cut(s.Of, 2 * LongestName).Trim(), Test = CheckKind.All.Contains(s.Test) ? s.Test : CheckKind.Filled,
                Temperature = Between(s.Temperature, 0, 2, 0.8), Longest = Math.Clamp(s.Longest, 16, 8192), Decimals = Math.Clamp(s.Decimals, 0, 6), Low = Between(s.Low, -1e12, 1e12, 1), High = Between(s.High, -1e12, 1e12, 10),
                Fields = s.Fields is null ? null : [.. s.Fields.Where(f => f is not null).Take(20).Select(f => new RecipeField(Cut(f.Name, LongestName).Trim(), Cut(f.About, 1000)))],
            })],
        };

        static string Cut(string? text, int most = LongestText) => text is null ? "" : text.Length > most ? text[..most] : text;
        static double Between(double n, double least, double most, double otherwise) => double.IsFinite(n) ? Math.Clamp(n, least, most) : otherwise;
    }

    /// <summary>What has to be put right before it can run, in the order of the steps. The number is the place of the step, <see cref="Beginning"/> for the file or <see cref="Ending"/> for the example.</summary>
    public List<(int Step, string What)> Problems()
    {
        var (all, known) = (new List<(int, string)>(), new HashSet<string>(Columns ?? [], StringComparer.OrdinalIgnoreCase));
        if (File is { Length: 0 }) all.Add((Beginning, "Choose the file that this recipe should go through."));
        for (var i = 0; i < Steps.Count; i++)
        {
            var step = Steps[i];
            if (step.Kind != StepKind.Check)
            {
                if (step.Name.Length == 0) Say("This step needs a name, so that later steps can use its result.");
                else if (!GoodName().IsMatch(step.Name)) Say($"\"{step.Name}\" can't be used as a name. Use letters, digits, spaces, - and _, and start with a letter.");
                else if (known.Contains(step.Name)) Say($"The name \"{step.Name}\" is already taken.");
            }
            foreach (var used in new[] { step.Text, step.System }.SelectMany(Fill.Names).Distinct(StringComparer.OrdinalIgnoreCase)) Look(used);
            switch (step.Kind)
            {
                case StepKind.Pick when Choices(step.Text).Count == 0: Say("Add at least one line to choose from."); break;
                case StepKind.Number when step.Low > step.High: Say("The smallest number is larger than the largest."); break;
                case StepKind.Write or StepKind.Score or StepKind.Judge or StepKind.Join when string.IsNullOrWhiteSpace(step.Text): Say(step.Kind == StepKind.Write ? "Say what the model should write." : step.Kind == StepKind.Judge ? "Ask the model something that it can answer with yes or no." : step.Kind == StepKind.Score ? "Say what the model should judge." : "Put something in here."); break;
                case StepKind.Fields:
                    if (step.Fields is not { Count: > 0 } fields || fields.Any(f => f.Name.Length == 0)) Say("Name everything that the model should write.");
                    else if (fields.FirstOrDefault(f => !GoodName().IsMatch(f.Name)) is { } bad) Say($"\"{bad.Name}\" can't be used as a name. Use letters, digits, spaces, - and _, and start with a letter.");
                    else if (fields.GroupBy(f => f.Name, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is { } twice) Say($"\"{twice.Key}\" is there twice.");
                    break;
                case StepKind.Check:
                    if (step.Of.Length == 0) Say("Choose what to check.");
                    else Look(step.Of);
                    if (step.Test is CheckKind.Has or CheckKind.HasNot && step.Text.Length == 0) Say("Say which words to look for.");
                    if (step.Test == CheckKind.Length && step.Low > step.High) Say("The shortest length is longer than the longest.");
                    break;
            }
            foreach (var made in Makes(step)) known.Add(made);

            void Say(string what) => all.Add((i, what));
            void Look(string name)
            {
                if (known.Contains(name)) return;
                Say(Steps.Skip(i).SelectMany(Makes).Contains(name, StringComparer.OrdinalIgnoreCase) ? $"{{{{{name}}}}} is made later. A step can only use what the steps before it made." : $"Nothing is called {{{{{name}}}}}.");
            }
        }
        if (string.IsNullOrWhiteSpace(Question)) all.Add((Ending, "Say what the user asks in an example."));
        if (string.IsNullOrWhiteSpace(Answer)) all.Add((Ending, "Say what the model should answer."));
        foreach (var name in new[] { System, Question, Answer }.SelectMany(Fill.Names).Distinct(StringComparer.OrdinalIgnoreCase))
            if (!known.Contains(name)) all.Add((Ending, $"Nothing is called {{{{{name}}}}}."));
        return all;
    }

    /// <summary>What a step can use, and with the number of all steps what the example can.</summary>
    public List<string> Known(int step) => [.. Columns ?? [], .. Steps.Take(step).SelectMany(Makes).Where(n => n.Length > 0)];

    /// <summary>A step gets another name, and everything that uses its result says so.</summary>
    public Recipe Renamed(int step, string name)
    {
        var old = Steps[step].Name;
        name = name.Trim();
        var all = Steps.Select((s, i) => i == step ? s with { Name = name } : s);
        if (old.Length == 0 || name.Length == 0 || old == name) return this with { Steps = [.. all] };
        string In(string text) => Fill.Renamed(text, old, name);
        return this with
        {
            Steps = [.. all.Select(s => s with { Text = In(s.Text), System = In(s.System), Of = Fill.Renamed(s.Of, old, name, true), Fields = s.Fields is null ? null : [.. s.Fields.Select(f => f with { About = In(f.About) })] })],
            System = In(System), Question = In(Question), Answer = In(Answer),
        };
    }

    /// <summary>What later steps can use of a step.</summary>
    public static IEnumerable<string> Makes(RecipeStep step) => step.Kind switch
    {
        StepKind.Check => [],
        StepKind.Fields => [step.Name, .. (step.Fields ?? []).Select(f => $"{step.Name}.{f.Name}")],
        _ => [step.Name],
    };

    /// <summary>What a step chooses from, and how often each comes.</summary>
    public static List<(string Text, int Times)> Choices(string text) =>
        [.. text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(l => Often().Match(l) is { Success: true } m && int.TryParse(m.Groups[1].Value, out var times) && times is > 0 and <= 1000 ? (m.Groups[2].Value, times) : (l, 1))];

    [GeneratedRegex(@"^(\d{1,4})x\s+(\S.*)$")] private static partial Regex Often();
    [GeneratedRegex(@"^\p{L}[\p{L}\p{M}\p{Nd} _-]*$")] private static partial Regex GoodName();
}

/// <summary>A text with places for the results of other steps: {{name}}, {{step.field}}, and {% if name %} ... {% else %} ... {% endif %}, as other programs of this kind write them.</summary>
public static partial class Fill
{
    /// <summary>The names of what a text uses.</summary>
    public static IEnumerable<string> Names(string text)
    {
        foreach (Match m in Marks().Matches(text))
            if (m.Groups["name"] is { Success: true } name) yield return name.Value.Trim();
            else if (m.Groups["if"].Success) yield return Condition(m.Groups["if"].Value).Name;
    }

    /// <summary>The text with everything in its place. What is not known stays empty.</summary>
    public static string In(string text, IReadOnlyDictionary<string, string> values)
    {
        var (made, at, shown) = (new StringBuilder(), 0, new Stack<(bool Outside, bool Now)>());
        bool On() => shown.Count == 0 || shown.Peek() is { Outside: true, Now: true };
        foreach (Match m in Marks().Matches(text))
        {
            if (On()) made.Append(text, at, m.Index - at);
            at = m.Index + m.Length;
            if (m.Groups["name"] is { Success: true } name) { if (On()) made.Append(values.GetValueOrDefault(name.Value.Trim(), "")); }
            else if (m.Groups["if"].Success) shown.Push((On(), Holds(m.Groups["if"].Value, values)));
            else if (shown.TryPop(out var one) && m.Groups["else"].Success) shown.Push(one with { Now = !one.Now });
        }
        if (On()) made.Append(text, at, text.Length - at);
        return made.ToString();
    }

    /// <param name="bare">The text is a name and nothing else.</param>
    public static string Renamed(string text, string old, string name, bool bare = false)
    {
        string One(string used) => used.Trim() is var it && (it.Equals(old, StringComparison.OrdinalIgnoreCase) || it.StartsWith(old + ".", StringComparison.OrdinalIgnoreCase)) ? used.Replace(it, name + it[old.Length..]) : used;
        return bare ? One(text) : Marks().Replace(text, m => m.Groups["name"].Success ? "{{" + One(m.Groups["name"].Value) + "}}"
            : m.Groups["if"].Success && Condition(m.Groups["if"].Value).Name is var of && One(of) is var now && now != of ? m.Value.Replace(of, now) : m.Value);
    }

    static bool Holds(string condition, IReadOnlyDictionary<string, string> values)
    {
        var (name, not, same) = Condition(condition);
        var value = values.GetValueOrDefault(name, "").Trim();
        return not != (same is null ? value.Length > 0 && !value.Equals("false", StringComparison.OrdinalIgnoreCase) : value.Equals(same, StringComparison.OrdinalIgnoreCase));
    }

    static (string Name, bool Not, string? Same) Condition(string text)
    {
        var m = If().Match(text.Trim());
        return m.Success ? (m.Groups["of"].Value.Trim(), m.Groups["not"].Success != (m.Groups["how"].Value == "!="), m.Groups["how"].Success ? m.Groups["same"].Value : null) : (text.Trim(), false, null);
    }

    [GeneratedRegex(@"\{\{(?<name>[^{}]*)\}\}|\{%-?\s*(?:if\s+(?<if>[^%]*?)|(?<else>else)|(?<end>endif))\s*-?%\}")] private static partial Regex Marks();
    [GeneratedRegex("""^(?<not>not\s+)?(?<of>[^=!"']+?)\s*(?:(?<how>==|!=)\s*["'](?<same>[^"']*)["'])?$""")] private static partial Regex If();
}

/// <summary>What a recipe goes through row by row: a table of the user, or a document in pieces.</summary>
public sealed record RecipeSeed(string File, List<string> Columns, List<List<string>> Rows, bool Cut = false)
{
    public const int MostColumns = 50;
    /// <summary>What a piece of a document is called.</summary>
    public const string Piece = "text";

    /// <summary>A row, by the names of its columns. After the last one it begins again.</summary>
    public Dictionary<string, string> Row(int at) => Columns.Zip(Rows[at % Rows.Count]).ToDictionary(p => p.First, p => p.Second, StringComparer.OrdinalIgnoreCase);

    /// <param name="pause">Called again and again. It decides when the page may draw and listen.</param>
    /// <exception cref="IOException">There is nothing to go through. With a sentence.</exception>
    public static async Task<RecipeSeed> OfAsync(TextFile file, Func<ValueTask> pause)
    {
        if (Path.GetExtension(file.Name).ToLowerInvariant() is ".json" or ".jsonl" or ".ndjson") return await OfJsonAsync(file, pause);
        if (file.HasTables && (await Table.OfAsync(file, pause)).MaxBy(t => t.Count) is { } table)
        {
            var width = Math.Min(table.Columns.Count, MostColumns);
            var rows = new List<List<string>>();
            for (var r = 0; r < table.Count; r++, await pause()) if (!table.IsTotal(r)) rows.Add([.. Enumerable.Range(0, width).Select(c => table[r, c])]);
            if (rows.Count > 0) return new(file.Name, Names(table.Columns.Take(width).Select(c => c.Title)), rows, table.Cut);
        }
        var pieces = (await Passages.OfAsync(file.Pages, pause, file.HasTables)).All.Select(p => p.Text.Trim()).Where(p => p.Length > 0).Select(p => new List<string> { p }).ToList();
        return pieces.Count > 0 ? new(file.Name, [Piece], pieces, file.Cut) : throw new IOException("There's no text in it.");
    }

    static async Task<RecipeSeed> OfJsonAsync(TextFile file, Func<ValueTask> pause)
    {
        var found = new Gathered();
        var text = string.Join('\n', file.Pages).Trim();
        var pieces = text.StartsWith('[') ? [text] : text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        foreach (var piece in text.StartsWith('{') && IsWhole(text) ? [text] : pieces)
        {
            try
            {
                using var read = JsonDocument.Parse(piece);
                foreach (var one in read.RootElement.ValueKind == JsonValueKind.Array ? read.RootElement.EnumerateArray().ToList() : [read.RootElement])
                {
                    found.Add(one);
                    await pause();
                }
            }
            catch (JsonException) { if (!file.Cut || pieces.Length == 1) throw new IOException(file.Cut ? "It's too long. Save it with one object in each line (JSON Lines)." : "It isn't valid JSON."); }
        }
        return found.Count > 0 ? found.Seed(file.Name, file.Cut) : throw new IOException("There are no objects with fields in it.");

        static bool IsWhole(string text)
        {
            try { using var _ = JsonDocument.Parse(text); return true; }
            catch (JsonException) { return false; }
        }
    }

    /// <summary>Rows that come one by one, each with its own fields.</summary>
    internal sealed class Gathered
    {
        readonly List<string> _names = [];
        readonly List<Dictionary<string, string>> _rows = [];

        /// <summary>Fields that are no texts.</summary>
        public HashSet<string> Without { get; } = [];
        public int Count => _rows.Count;

        public void Add(JsonElement one)
        {
            if (one.ValueKind != JsonValueKind.Object) return;
            var row = new Dictionary<string, string>();
            foreach (var p in one.EnumerateObject())
            {
                if (Without.Contains(p.Name)) continue;
                if (!_names.Contains(p.Name)) { if (_names.Count == MostColumns) continue; _names.Add(p.Name); }
                row[p.Name] = p.Value.ValueKind switch { JsonValueKind.String => p.Value.GetString()!, JsonValueKind.Null => "", _ => p.Value.GetRawText() };
            }
            if (row.Count > 0) _rows.Add(row);
        }

        public RecipeSeed Seed(string file, bool cut) => new(file, Names(_names), _rows.ConvertAll(r => _names.ConvertAll(n => r.GetValueOrDefault(n, ""))), cut);
    }

    /// <summary>Without what would end a place in a text, and each of them once.</summary>
    static List<string> Names(IEnumerable<string> titles)
    {
        var all = new List<string>();
        foreach (var title in titles)
        {
            var name = string.Concat(title.Where(c => c is not ('{' or '}' or '%'))).Trim() is { Length: > 0 } good ? good : $"Column {all.Count + 1}";
            var unique = name;
            for (var n = 2; all.Contains(unique, StringComparer.OrdinalIgnoreCase); n++) unique = $"{name} {n}";
            all.Add(unique);
        }
        return all;
    }
}

/// <summary>What a run has made.</summary>
/// <param name="Name">Of the recipe.</param>
/// <param name="Lines">An example in each, as the Train page reads them.</param>
/// <param name="Left">Why rows were left out, and how many for each reason.</param>
/// <param name="Wanted">How many examples there should be.</param>
public sealed record RecipeResult(string Id, string Recipe, string Name, DateTime At, int Wanted, List<string> Lines, Dictionary<string, int> Left);

/// <summary>A row that was made.</summary>
/// <param name="Values">The results by name, in the order of the steps.</param>
/// <param name="Left">Why it was left out. Null: it is good.</param>
public sealed record RecipeRow(IReadOnlyDictionary<string, string> Values, string? Left = null);

/// <summary>Makes the rows of a recipe one after another.</summary>
/// <param name="chance">Something at random from 0 up to 1.</param>
/// <param name="ask">Asks a model, and comes back with all it has written.</param>
public sealed class RecipeRun(Recipe recipe, Func<double> chance, Func<RecipeStep, IReadOnlyList<AiChatMessage>, AiGenerationOptions, CancellationToken, Task<string>> ask)
{
    /// <summary>How often a model is asked for the same when its answer has not the form it should have.</summary>
    public const int Tries = 3;

    readonly Dictionary<int, HashSet<string>> _seen = [];

    /// <param name="brought">A row of the user's own file.</param>
    /// <param name="onStep">Is told which step begins.</param>
    public async Task<RecipeRow> NextAsync(IReadOnlyDictionary<string, string>? brought, Action<int>? onStep, CancellationToken stop)
    {
        var values = new Dictionary<string, string>(brought ?? new Dictionary<string, string>(), StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < recipe.Steps.Count; i++)
        {
            stop.ThrowIfCancellationRequested();
            onStep?.Invoke(i);
            var step = recipe.Steps[i];
            switch (step.Kind)
            {
                case StepKind.Pick: values[step.Name] = Fill.In(OneOf(Recipe.Choices(step.Text)), values); break;
                case StepKind.Number: values[step.Name] = NumberOf(step); break;
                case StepKind.Join: values[step.Name] = Fill.In(step.Text, values); break;
                case StepKind.Check:
                    if (Wrong(i, step, values) is { } why) return new(values, why);
                    break;
                case StepKind.Write:
                    if (await AskAsync(step, Fill.In(step.Text, values), values, s => s.Length > 0 ? s : null, stop) is not { } text) return new(values, $"{step.Name}: the model wrote nothing.");
                    values[step.Name] = text;
                    break;
                case StepKind.Score:
                    if (await AskAsync(step, $"{Fill.In(step.Text, values)}\n\n{Mark}", values, MarkIn, stop) is not { } mark) return new(values, $"{step.Name}: the model gave no mark.");
                    values[step.Name] = mark;
                    break;
                case StepKind.Judge:
                    if (await AskAsync(step, $"{Fill.In(step.Text, values)}\n\n{YesOrNo}", values, YesIn, stop) is not { } yes) return new(values, $"{step.Name}: the model said neither yes nor no.");
                    values[step.Name] = yes;
                    break;
                case StepKind.Fields:
                    var fields = step.Fields!;
                    if (await AskAsync(step, FormOf(step, values), values, s => FieldsIn(s, fields) is { } all ? JsonSerializer.Serialize(all, Written) : null, stop) is not { } json) return new(values, $"{step.Name}: the model didn't fill in everything.");
                    values[step.Name] = json;
                    foreach (var (name, value) in FieldsIn(json, fields)!) values[$"{step.Name}.{name}"] = value;
                    break;
            }
        }
        return new(values);
    }

    /// <summary>The example that a row becomes, as the Train page reads it.</summary>
    public string Example(RecipeRow row)
    {
        var messages = new List<Dictionary<string, string>>();
        if (Fill.In(recipe.System, row.Values).Trim() is { Length: > 0 } system) messages.Add(new() { ["role"] = "system", ["content"] = system });
        messages.Add(new() { ["role"] = "user", ["content"] = Fill.In(recipe.Question, row.Values).Trim() });
        messages.Add(new() { ["role"] = "assistant", ["content"] = Fill.In(recipe.Answer, row.Values).Trim() });
        return $"{{\"messages\":[{string.Join(',', messages.Select(m => JsonSerializer.Serialize(m, Written)))}]}}";
    }

    async Task<string?> AskAsync(RecipeStep step, string question, IReadOnlyDictionary<string, string> values, Func<string, string?> read, CancellationToken stop)
    {
        List<AiChatMessage> messages = [.. step.Kind switch { StepKind.Judge => Judged, StepKind.Score => Marked, _ => [] }, new("user", question)];
        if (Fill.In(step.System, values).Trim() is { Length: > 0 } system) messages.Insert(0, new("system", system));
        for (var i = 0; i < Tries; i++)
        {
            // Asked again without any chance, it would say the same again.
            var brief = step.Kind is StepKind.Score or StepKind.Judge;
            var heat = brief && i == 0 ? 0 : Math.Max(step.Temperature, i * 0.4);
            var said = await ask(step, messages, new() { MaxOutputTokens = brief ? 16 : step.Longest, Temperature = (float)heat, Strategy = heat > 0 ? "top_p" : "greedy", TopP = 0.95f }, stop);
            stop.ThrowIfCancellationRequested();
            if (read(said.Trim()) is { } good) return good;
        }
        return null;
    }

    static string FormOf(RecipeStep step, IReadOnlyDictionary<string, string> values)
    {
        var text = new StringBuilder(Fill.In(step.Text, values).Trim());
        text.Append("\n\nAnswer with a JSON object only, with exactly these fields:");
        foreach (var field in step.Fields!) text.Append($"\n- \"{field.Name}\"{(field.About.Trim() is { Length: > 0 } about ? $": {Fill.In(about, values)}" : "")}");
        return text.Append($"\n\nThe form is {JsonSerializer.Serialize(step.Fields!.ToDictionary(f => f.Name, _ => "..."), Written)}").ToString().Trim();
    }

    /// <summary>What a model has written into the fields, also when there are words around it. Null: something is missing.</summary>
    public static Dictionary<string, string>? FieldsIn(string said, IReadOnlyList<RecipeField> fields)
    {
        for (var from = said.IndexOf('{'); from >= 0; from = said.IndexOf('{', from + 1))
        {
            var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(said[from..]), new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            try
            {
                using var read = JsonDocument.ParseValue(ref reader); // it ends with the object, whatever comes after it
                var all = new Dictionary<string, string>();
                foreach (var field in fields)
                {
                    var there = read.RootElement.EnumerateObject().Where(p => p.Name.Trim().Equals(field.Name, StringComparison.OrdinalIgnoreCase)).Select(p => (JsonElement?)p.Value).FirstOrDefault();
                    var text = there is not { } value ? "" : value.ValueKind switch { JsonValueKind.String => value.GetString()!, JsonValueKind.Null => "", _ => value.GetRawText() };
                    if (text.Trim() is not { Length: > 0 } good || good == "...") { all = null; break; }
                    all[field.Name] = good;
                }
                if (all is not null) return all;
            }
            catch (JsonException) { }
        }
        return null;
    }

    const string YesOrNo = "Answer with yes or no only.", Mark = "Give a mark from 1 (very bad) to 5 (very good). Answer with the number only.";

    /// <summary>
    /// What a model has judged before, or so it believes. Without this, small models say yes to everything. Measured on 2026-12-30 with ten answers to questions about two texts, half of them wrong: Qwen3 0.6B got
    /// all ten right with these four, eight with three of them (one yes, two no). Marks from 1 to 5: Qwen3 1.7B got all ten right with these four and five without them (measured by Lore); 0.6B gave everything a 1 either way.
    /// </summary>
    static readonly AiChatMessage[] Judged = Before(YesOrNo, "yes", "no"), Marked = Before(Mark, "5", "1");

    static AiChatMessage[] Before(string end, string good, string bad) => [.. new[]
    {
        ("What do cows eat?", "Cows are made of glass.", bad), ("What is 2 + 2?", "4", good), ("Which months are in spring?", "March and December.", bad), ("What is the capital of France?", "It is Paris.", good),
    }.SelectMany(j => new AiChatMessage[] { new("user", $"Question: {j.Item1}\nAnswer: {j.Item2}\n\nIs the answer correct?\n\n{end}"), new("assistant", j.Item3) })];

    static string? YesIn(string said) => Regex.Match(said, @"^\W*(yes|no)\b", RegexOptions.IgnoreCase) is { Success: true } m ? m.Groups[1].Value.ToLowerInvariant() : null;

    static string? MarkIn(string said) => Regex.Match(said, @"(?<![\d.,])[1-5](?![\d]|[.,]\d)") is { Success: true } m ? m.Value : null;

    string OneOf(List<(string Text, int Times)> all)
    {
        var at = chance() * all.Sum(c => c.Times);
        foreach (var (text, times) in all) if ((at -= times) < 0) return text;
        return all[^1].Text;
    }

    string NumberOf(RecipeStep step)
    {
        var size = Math.Pow(10, step.Decimals);
        var (low, high) = (Math.Ceiling(step.Low * size), Math.Floor(step.High * size));
        return (Math.Min(high, low + Math.Floor(chance() * (high - low + 1))) / size).ToString("F" + step.Decimals, CultureInfo.InvariantCulture);
    }

    string? Wrong(int place, RecipeStep step, IReadOnlyDictionary<string, string> values)
    {
        var value = values.GetValueOrDefault(step.Of, "").Trim();
        var words = step.Test is CheckKind.Has or CheckKind.HasNot ? Fill.In(step.Text, values).Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries) : [];
        switch (step.Test)
        {
            case CheckKind.Filled: return value.Length > 0 ? null : $"{step.Of} is empty.";
            case CheckKind.Yes: return value.Equals("yes", StringComparison.OrdinalIgnoreCase) ? null : $"{step.Of} isn't yes.";
            case CheckKind.Length: return value.Length < step.Low ? $"{step.Of} is too short." : value.Length > step.High ? $"{step.Of} is too long." : null;
            case CheckKind.AtLeast: return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && n >= step.Low ? null : $"{step.Of} is {(value.Length > 0 && value.Length < 20 ? value : "not a number")}, and not at least {step.Low.ToString(CultureInfo.InvariantCulture)}.";
            case CheckKind.Has: return words.FirstOrDefault(w => !value.Contains(w, StringComparison.OrdinalIgnoreCase)) is { } lacks ? $"{step.Of} doesn't contain \"{lacks}\"." : null;
            case CheckKind.HasNot: return words.FirstOrDefault(w => value.Contains(w, StringComparison.OrdinalIgnoreCase)) is { } has ? $"{step.Of} contains \"{has}\"." : null;
            case CheckKind.Json:
                try { using var _ = JsonDocument.Parse(value); return null; }
                catch (JsonException) { return $"{step.Of} isn't valid JSON."; }
            case CheckKind.New: return (_seen.TryGetValue(place, out var seen) ? seen : _seen[place] = []).Add(string.Concat(value.Where(char.IsLetterOrDigit)).ToUpperInvariant()) ? null : $"{step.Of} was there before.";
            default: return null;
        }
    }

    static readonly JsonSerializerOptions Written = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, TypeInfoResolver = BrainJson.Default };
}
