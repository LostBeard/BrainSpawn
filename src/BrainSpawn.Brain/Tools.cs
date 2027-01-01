using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using SpawnDev.AI;

namespace BrainSpawn.Brain;

/// <summary>Something a model can have done, instead of guessing.</summary>
/// <param name="Name">What the model calls it: letters, digits, _ and -.</param>
/// <param name="Title">What the user reads.</param>
/// <param name="About">When to use it, for the model and the user.</param>
/// <param name="Schema">The arguments, as a JSON schema.</param>
/// <param name="Risky">It may change something, or tell something to somebody else.</param>
/// <param name="Hint">What only the model has to know, when to use it for example.</param>
/// <param name="From">The name of the server that has it. Null: BrainSpawn itself.</param>
public sealed record ToolInfo(string Name, string Title, string About, string Schema, bool Risky = false, string? Hint = null, string? From = null)
{
    /// <summary>Where it stands alone.</summary>
    [JsonIgnore] public string FullTitle => From is null ? Title : $"{Title} ({From})";
}

/// <summary>What came of it, as the model reads it.</summary>
/// <param name="Made">What it has put into the library (<see cref="Creation.Id"/>).</param>
/// <param name="Sources">Where the text is from, for the user to read on.</param>
public sealed record ToolResult(string Text, bool Failed = false, string? Made = null, List<Source>? Sources = null);

/// <summary>A page that a tool has read.</summary>
public sealed record Source(string Title, string Address)
{
    /// <summary>It comes from outside, also from other devices and out of backups, and is made into a link.</summary>
    [JsonIgnore] public bool IsLink => Uri.TryCreate(Address, UriKind.Absolute, out var to) && to.Scheme is "https" or "http";
}

/// <summary>A tool that was used for an answer.</summary>
/// <param name="Arguments">As JSON.</param>
/// <param name="Before">What the model wrote before it asked for the tool.</param>
/// <param name="Made">What it has put into the library (<see cref="Creation.Id"/>).</param>
public sealed record ToolStep(string Tool, string Title, string Arguments, string Result, bool Failed = false, string? Before = null, string? Made = null, List<Source>? Sources = null);

public interface IToolBox
{
    /// <param name="only">The names of those that are wanted. The others are not looked for.</param>
    Task<IReadOnlyList<ToolInfo>> ListAsync(IReadOnlyCollection<string>? only = null);
    /// <summary>Says what went wrong in the result: the model can go on with that. Throws only when it was stopped.</summary>
    Task<ToolResult> UseAsync(string name, string arguments, CancellationToken stop);
}

/// <summary>When the user is asked before a tool is used.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ToolPermission>))]
public enum ToolPermission { AskWhenRisky, AlwaysAsk, NeverAsk }

public enum ToolDecision { Use, Ask, Refuse }

/// <summary>What stands between a model and a tool, and how both read each other.</summary>
public static partial class Tools
{
    /// <summary>How often a model may ask for tools before it has to answer.</summary>
    public const int MostRounds = 8;

    /// <summary>
    /// Told to an assistant that has tools. Without it Qwen3 0.6B calls a tool once and makes up the next results itself: it did right with 18 of 32 questions, and with it
    /// with all. Small changes of the words cost several of them.
    /// </summary>
    public const string Rule = "When a tool can help with what the user asks, call it first, every time, also when you have called it before. Never answer from memory what a tool can tell you. Otherwise answer yourself.";

    /// <summary>With <see cref="AskUser"/> alone there is nothing to look up: a model that is told to call it every time asks the user everything.</summary>
    public static string RuleFor(IReadOnlyList<ToolInfo> given) => given.All(t => t.Name == AskUser.Name) ? "" : Rule;

    /// <summary>How often in one answer a model may write a call that nobody can read. After that it has to answer without tools.</summary>
    public const int MostBroken = 2;

    /// <summary>A call that could not be read, with all that the model wrote instead of its arguments.</summary>
    public static AiToolCall Broken(string written) => new(NameIn().Match(written) is { Success: true } name ? name.Groups[1].Value : "", written);

    /// <summary>Arguments are always a JSON object. What is none is what <see cref="Broken"/> has made.</summary>
    public static bool IsBroken(AiToolCall call)
    {
        try { using var json = JsonDocument.Parse(call.ArgumentsJson); return json.RootElement.ValueKind != JsonValueKind.Object; }
        catch (JsonException) { return true; }
    }

    [System.Text.RegularExpressions.GeneratedRegex("\"name\"\\s*:\\s*\"([\\w.-]{1,64})\"")] private static partial System.Text.RegularExpressions.Regex NameIn();

    /// <summary>What a model reads that wants to make the same thing once more in one answer.</summary>
    public const string MadeAlready = "This is made already, and the user sees it. Do not make it again. Say one short sentence about it.";

    /// <summary>Whether a model asks once more for what was just made. Asked for one picture, Qwen3 1.7B goes on and draws it in every other shape, with the same words. So only the words count.</summary>
    public static bool IsAgain(AiToolCall call, ToolStep made)
    {
        return made.Made is not null && made.Tool == call.Name && string.Equals(WordsOf(call.ArgumentsJson), WordsOf(made.Arguments), StringComparison.OrdinalIgnoreCase);

        static string WordsOf(string arguments)
        {
            try
            {
                using var json = JsonDocument.Parse(arguments);
                return json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty("description", out var words) ? words.ToString().Trim() : arguments;
            }
            catch (JsonException) { return arguments; }
        }
    }

    /// <summary>Of a result, in characters. More would push the chat itself out of a small model's sight.</summary>
    public const int LongestResult = 6000;

    /// <summary>
    /// The one place that decides. A tool the assistant does not have is refused whatever the model, the user's text or another tool's result says, and "do not ask" never gives an
    /// assistant a tool.
    /// </summary>
    /// <param name="given">What the assistant has.</param>
    /// <param name="agreed">What the user has allowed for the rest of the chat.</param>
    /// <param name="agreement">See <see cref="Agreement"/>. Null: the name.</param>
    public static ToolDecision Decide(string name, IEnumerable<ToolInfo> given, ToolPermission permission, IReadOnlySet<string> agreed, string? agreement = null) =>
        given.FirstOrDefault(t => t.Name == name) is not { } tool ? ToolDecision.Refuse
        : name == AskUser.Name || permission == ToolPermission.NeverAsk || agreed.Contains(agreement ?? name) || permission == ToolPermission.AskWhenRisky && !tool.Risky ? ToolDecision.Use
        : ToolDecision.Ask;

    /// <summary>
    /// What the user allows for the rest of a chat: a tool, and of web pages only those of the same website. Otherwise a page could have the model open an address of its choice, with
    /// something from the chat in it.
    /// </summary>
    public static string Agreement(string name, string arguments)
    {
        if (name != WebPage.Name) return name;
        try
        {
            using var json = JsonDocument.Parse(arguments);
            return $"{name} {(json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty("address", out var given) ? WebPage.AddressOf(given.ToString())?.IdnHost : null) ?? "?"}";
        }
        catch (JsonException) { return name + " ?"; }
    }

    static readonly JsonWriterOptions Plain = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }; // a model imitates what it reads, \u0027 too

    /// <summary>The tool as every model's template takes it.</summary>
    public static string Definition(ToolInfo tool) => Write(json =>
    {
        json.WriteStartObject();
        json.WriteString("type", "function");
        json.WriteStartObject("function");
        json.WriteString("name", tool.Name);
        json.WriteString("description", tool.Hint is { } hint ? $"{tool.About} {hint}" : tool.About);
        json.WritePropertyName("parameters");
        using (var schema = JsonDocument.Parse(tool.Schema)) schema.RootElement.WriteTo(json);
        json.WriteEndObject();
        json.WriteEndObject();
    });

    /// <summary>A used tool as the model reads it when it goes on: what it asked for, and what came of it.</summary>
    public static IEnumerable<AiChatMessage> Told(ToolStep step)
    {
        var arguments = Quoted(step.Arguments);
        try { using var read = JsonDocument.Parse(step.Arguments); arguments = Spaced(read.RootElement); }
        catch (JsonException) { }
        yield return new("assistant", (step.Before is { Length: > 0 } before ? before + "\n" : "") + $"<tool_call>\n{{\"name\": {Quoted(step.Tool)}, \"arguments\": {arguments}}}\n</tool_call>");
        yield return new("user", $"<tool_response>\n{step.Result}\n</tool_response>");
    }

    /// <summary>With a space after each colon and comma, as models write it. So a chat that goes on begins with the very same words, and an assistant that learns from it learns its own way of writing.</summary>
    static string Spaced(JsonElement json) => json.ValueKind switch
    {
        JsonValueKind.Object => "{" + string.Join(", ", json.EnumerateObject().Select(p => $"{Quoted(p.Name)}: {Spaced(p.Value)}")) + "}",
        JsonValueKind.Array => "[" + string.Join(", ", json.EnumerateArray().Select(Spaced)) + "]",
        JsonValueKind.String => Quoted(json.GetString()!),
        _ => json.GetRawText(),
    };

    static string Quoted(string text) => Write(json => json.WriteStringValue(text));

    /// <summary>
    /// A tool's words, so that they cannot pass for anything else: without the marks that end a result, begin a call or change the speaker, and not longer than a small model can take.
    /// </summary>
    public static string Tame(string result)
    {
        foreach (var mark in (string[])["<tool_response>", "</tool_response>", "<tool_call>", "</tool_call>", "<|", "|>", "<start_of_turn>", "<end_of_turn>", "[INST]", "[/INST]"])
            result = result.Replace(mark, " ", StringComparison.OrdinalIgnoreCase);
        result = result.Trim();
        return result.Length <= LongestResult ? result : result[..LongestResult] + $"\n(cut short: this is the beginning of {result.Length:N0} characters)";
    }

    static string Write(Action<Utf8JsonWriter> write)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer, Plain)) write(json);
        return System.Text.Encoding.UTF8.GetString(buffer.ToArray());
    }
}

/// <summary>What every assistant can be given without anything being installed. None of it changes anything, and only what counts as risky tells somebody something.</summary>
/// <param name="pages">Null: web pages cannot be read here, so that is not offered.</param>
/// <param name="code">Null: programs cannot be run here, so that is not offered.</param>
/// <param name="user">Somebody sits in front of it who can be asked. Who uses it puts <see cref="AskUser.With"/> around it.</param>
public sealed class OwnTools(TimeProvider clock, IPictures? pictures = null, Wikipedia? wikipedia = null, IWebPages? pages = null, IWebSearch? search = null, bool user = false, ICodeRunner? code = null) : IToolBox
{
    const string DrawSchema = """{"type":"object","properties":{"description":{"type":"string","description":"What the picture shows, in English, in one or two full sentences: the subject, the surroundings, the light and the style"},"shape":{"type":"string","enum":["square","wide","tall"]}},"required":["description"]}""";

    public static readonly IReadOnlyList<ToolInfo> All =
    [
        new("current_time", "Clock", "Tells the date, the day of the week and the time now.", """{"type":"object","properties":{}}""", Hint: "What it said before is out of date."),
        new("calculate", "Calculator", "Calculates exactly.",
            """{"type":"object","properties":{"expression":{"type":"string","description":"For example: (12.5 * 3 + 7) / 2. Also ^, %, sqrt(), round(), min(), max(), sin(), ln(), pi"}},"required":["expression"]}""", Hint: "Use it for every sum, price, percentage or amount, also a small one."),
        new("draw_picture", "Draw a picture", "Draws a picture and shows it to the user.", DrawSchema, Hint: "Use it when the user wants a picture, a drawing or a photo."),
        AskUser.Info,
        CodeTool.Info,
        Wikipedia.Info,
        WebSearch.Info,
        WebPage.Info,
    ];

    /// <summary>Those that work here.</summary>
    public static IEnumerable<ToolInfo> Here(bool readsPages) => All.Where(t => readsPages || t.Name != WebPage.Name);

    /// <summary>As the user knows it.</summary>
    public static string TitleOf(string name) => All.FirstOrDefault(t => t.Name == name)?.Title ?? name;

    public async Task<IReadOnlyList<ToolInfo>> ListAsync(IReadOnlyCollection<string>? only = null)
    {
        var some = new List<ToolInfo>();
        foreach (var tool in All.Where(t => only is null || only.Contains(t.Name)))
        {
            var (works, through) = tool.Name switch
            {
                AskUser.Name => (user, null),
                CodeTool.Name => (code is not null, null),
                WebPage.Name => (pages is { Works: true }, pages?.Through),
                WebSearch.Name => search is null ? (false, null) : await search.WhoAsync(),
                _ => (true, null),
            };
            if (works) some.Add(through is null ? tool : tool with { About = $"{tool.About} {through} does it for this device." });
        }
        return some;
    }

    public async Task<ToolResult> UseAsync(string name, string arguments, CancellationToken stop)
    {
        try
        {
            return name switch
            {
                "current_time" => new ToolResult(clock.GetLocalNow().ToString("dddd, MMMM d, yyyy, HH:mm (UTCzzz)", System.Globalization.CultureInfo.InvariantCulture)),
                "calculate" => Calculate(arguments),
                "draw_picture" => await DrawAsync(arguments, stop),
                CodeTool.Name when code is not null => await RunAsync(code, Text(arguments, "code"), stop),
                Wikipedia.Name when wikipedia is not null => await wikipedia.LookUpAsync(arguments, stop),
                WebPage.Name when pages is not null => Text(arguments, "address") is { Length: > 0 } address ? await pages.ReadAsync(address, Text(arguments, "looking_for"), stop) : new("'address' is missing: which page to read.", Failed: true),
                WebSearch.Name when search is not null => await search.SearchAsync(Text(arguments, "query"), stop),
                _ => new ToolResult($"There is no tool named {name}.", Failed: true),
            };
        }
        catch (Exception ex) when (ex is FormatException or JsonException or DivideByZeroException or OverflowException) { return new ToolResult(ex.Message, Failed: true); }
    }

    static string Text(string arguments, string name)
    {
        using var json = JsonDocument.Parse(arguments);
        return json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty(name, out var given) ? given.ToString().Trim() : "";
    }

    static async Task<ToolResult> RunAsync(ICodeRunner code, string program, CancellationToken stop)
    {
        if (program.Length == 0) return new("'code' is missing: the program to run.", Failed: true);
        try
        {
            var result = await code.RunAsync(program, stop);
            return new(result.Text, result.Failed);
        }
        catch (Exception ex) when (!stop.IsCancellationRequested) { return new("The program could not be run. " + ex.Message, Failed: true); }
    }

    async Task<ToolResult> DrawAsync(string arguments, CancellationToken stop)
    {
        if (pictures is null || await pictures.PainterAsync() is not { } painter) return new("There is no model that draws, neither here nor on a connected device. The user can download one on the page Create.", Failed: true);
        using var json = JsonDocument.Parse(arguments);
        string Text(string name) => json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty(name, out var given) ? given.ToString().Trim() : "";
        var words = Text("description");
        if (words.Length == 0) return new("'description' is missing: what the picture should show.", Failed: true);
        if (words.Length > Creation.LongestDescription) words = words[..Creation.LongestDescription];
        var (width, height) = Text("shape") switch { "wide" => (768, 512), "tall" => (512, 768), _ => (512, 512) };
        if (ModelCatalogue.Painting(painter.NameThere)!.WrongSize(width, height) is not null) (width, height) = (512, 512);
        try
        {
            var made = await pictures.DrawAsync(Creation.Draw(words, painter.NameThere, width, height) with { On = painter.On }, stop);
            return new($"Here is the picture: {words}", Made: made.Id); // small models repeat this as their answer
        }
        catch (Exception ex) when (!stop.IsCancellationRequested) { return new("It was not drawn. " + ex.Message, Failed: true); }
    }

    static ToolResult Calculate(string arguments)
    {
        using var json = JsonDocument.Parse(arguments);
        var expression = json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty("expression", out var given) ? given.ToString() : "";
        return new($"{expression.Trim()} = {Calculator.Calculate(expression)}");
    }
}
