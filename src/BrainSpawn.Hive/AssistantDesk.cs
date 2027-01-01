using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using BrainSpawn.Brain;
using SpawnDev.AI;

namespace BrainSpawn.Hive;

/// <summary>An assistant as the other devices see it. What it is told, what it has noted and what its tools are stays where it lives.</summary>
/// <param name="Model">The model it answers with there.</param>
/// <param name="Thinks">It reasons first, unless the user turns that off.</param>
/// <param name="Forgets">It takes no notes from a question that asks for none (<see cref="AssistantQuestion.Temporary"/>). An older version does not know that, and would.</param>
/// <param name="TakesPictures">Pictures can be sent with a question. An older version does not say so: it would leave them out and answer all the same.</param>
public sealed record LentAssistant(string Id, string Name, string About, int Color, string Model, bool Thinks = false, bool TakesPictures = false, bool Forgets = false);

/// <param name="Role">"user" or "assistant".</param>
/// <param name="Own">What the user has written, when the text has more than that, as from a file. Notes are taken only from this.</param>
/// <param name="Pictures">What it shows: each one's file in base64, or its id when that device was sent it before.</param>
public sealed record Said(string Role, string Text, string? Own = null, List<string>? Pictures = null)
{
    /// <summary>As the model gets it.</summary>
    /// <exception cref="IOException">With a sentence.</exception>
    public AiChatMessage Told()
    {
        try { return new(Role, Text) { Pictures = Pictures is { Count: > 0 } shown ? [.. shown.Select(p => p.StartsWith("sha256:", StringComparison.Ordinal) ? AiChatPicture.FromId(p) : AiChatPicture.FromFile(Convert.FromBase64String(p)))] : null }; }
        catch (Exception ex) when (ex is FormatException or ArgumentException) { throw new IOException("One of the pictures didn't arrive in one piece.", ex); }
    }

    /// <summary>The same way back, for sending.</summary>
    public static List<string>? Of(IReadOnlyList<AiChatPicture>? pictures) => pictures is { Count: > 0 } ? [.. pictures.Select(p => p.File is { } file ? Convert.ToBase64String(file) : p.Id)] : null;
}

/// <summary>What another device wants of an assistant here.</summary>
/// <param name="Chat">The id of the chat. What was noted from it is in it, so the assistant is not told that again.</param>
/// <param name="Messages">All of the chat, the question last.</param>
/// <param name="Model">One of this device's models. Null: the assistant's own.</param>
/// <param name="Agreed">The tools the user has allowed for the rest of this chat.</param>
/// <param name="Gist">Sentences from what was said before these messages, when the chat is too long for the model (<see cref="BrainSpawn.Brain.Gist"/>).</param>
/// <param name="Temporary">Nothing of this chat is to be kept, so no notes are taken from it.</param>
public sealed record AssistantQuestion(string Assistant, string Chat, List<Said> Messages, bool Think = false, string? Model = null, List<string>? Agreed = null, string? Gist = null, bool Temporary = false);

/// <summary>A tool that the user has to allow first.</summary>
public sealed record ToolWish(string Id, ToolInfo Tool, string Arguments);

public sealed record ToolAnswer(string Id, bool Yes);

/// <summary>A piece of the answer.</summary>
/// <param name="Uses">The tool that is being used now.</param>
/// <param name="Step">A tool that was used. Text that follows is a new one.</param>
/// <param name="Lost">Tools it should have and that are not there just now.</param>
/// <param name="Reason">In the last piece: why it ended, "stop" or "length".</param>
/// <param name="Speed">Likewise, in tokens per second.</param>
/// <param name="Read">Likewise, how many tokens the model has read.</param>
public sealed record AssistantLine(string? Thought = null, string? Text = null, string? Uses = null, ToolWish? Wish = null, ToolStep? Step = null, List<string>? Lost = null, string? Reason = null, double? Speed = null, int? Read = null, string? Error = null);

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(AssistantQuestion))]
[JsonSerializable(typeof(AssistantLine))]
[JsonSerializable(typeof(ToolAnswer))]
public sealed partial class DeskJson : JsonSerializerContext;

/// <summary>
/// The assistants of this device, for the others. The whole answer is made here, with their instructions, notes and tools. The other device sends its chat and gets the text, what
/// was done on the way, and the question whether a tool may be used.
/// </summary>
/// <param name="lender">The models of this device.</param>
public sealed class AssistantDesk(IAssistantStore assistants, MemoryBook book, IToolBox tools, ILender lender, Action<string> log)
{
    /// <summary>Where another device asks an assistant, and where it says whether a tool may be used.</summary>
    public const string Ask = "/hive/assistant", Allow = "/hive/allow";

    /// <summary>Where another device has something looked up on the web (<see cref="ToolCall"/>), because a page in a browser cannot. It gets a <see cref="ToolResult"/>.</summary>
    public const string Look = "/hive/look";
    static readonly string[] Looks = [WebPage.Name, WebSearch.Name];

    /// <summary>
    /// It does that for the others. Only the desktop app: a page in a browser has another device do it, and two that offered what they borrow would send each other round in circles.
    /// </summary>
    public bool LooksThingsUp { get; init; }

    /// <summary>Which of these work here, by name. Null: none.</summary>
    public async Task<List<string>?> LooksAsync() => LooksThingsUp && (await tools.ListAsync(Looks)).Where(t => Looks.Contains(t.Name)).Select(t => t.Name).ToList() is { Count: > 0 } some ? some : null;

    /// <summary>The user was asked over there. Nothing but these is done for a call that comes from outside.</summary>
    public async Task<ToolResult?> LookAsync(string from, ToolCall call, CancellationToken stop)
    {
        if (await LooksAsync() is not { } some || !some.Contains(call.Name)) return null;
        log($"hive: {from} has used {call.Name}"); // not for what
        return await tools.UseAsync(call.Name, call.Arguments, stop);
    }

    /// <summary>
    /// Notes wait until nobody has asked anything for this long. The engine keeps one text in its memory: taking them at once would make it read the chat again for the next question.
    /// </summary>
    public TimeSpan NotesAfter { get; set; } = TimeSpan.FromSeconds(20);

    /// <summary>An assistant was added, changed or deleted.</summary>
    public event Action? Changed { add => assistants.Changed += value; remove => assistants.Changed -= value; }

    /// <param name="offer">What this device lends. Without a model nobody can answer.</param>
    public async Task<List<LentAssistant>> OfferAsync(DeviceOffer offer)
    {
        if (offer.Models.Count == 0) return [];
        try { return [.. (await assistants.ListAsync()).OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).Select(a => new LentAssistant(a.Id, a.Name, a.About, a.Color, ModelFor(a, offer).Name, a.Choices.Think, TakesPictures: true, Forgets: true))]; }
        catch (Exception ex) { log($"hive: the assistants could not be read: {ex.Message}"); return []; }
    }

    /// <summary>Who answers for this assistant: the model that is wanted, its own, or else the best one here.</summary>
    public static ModelInfo ModelFor(Assistant who, DeviceOffer offer, string? wanted = null)
    {
        ModelInfo? Named(string? name) => offer.Models.Find(m => m.Name == name && (!m.Private || name == who.Model)); // nobody answers with what another one has learned
        return Named(wanted) ?? Named(who.Model) ?? Named(ModelCatalogue.ForLargeDevices.Name) ?? Named(ModelCatalogue.Default.Name) ?? offer.Models.Find(m => !m.Private) ?? offer.Models[0];
    }

    /// <summary>Null: there is none with this id.</summary>
    public async Task<Assistant?> FindAsync(string id) => (await assistants.ListAsync()).Find(a => a.Id == id);

    /// <param name="from">The device that asks, by name.</param>
    /// <param name="mayIt">Asks the user there.</param>
    /// <exception cref="IOException">With a sentence.</exception>
    public async Task AnswerAsync(string from, AssistantQuestion question, DeviceOffer offer, Func<ToolWish, Task<bool>> mayIt, Action<AssistantLine> write, CancellationToken stop)
    {
        if (question.Messages is not { Count: > 0 } said || said.Any(m => m is not { Role: "user" or "assistant", Text: not null })) throw new IOException("This isn't a chat."); // its instructions come from here only
        if (offer.Models.Count == 0 || await FindAsync(question.Assistant) is not { } who) throw new IOException("That assistant is no longer on the other device.");
        await AnswerAsync(from, who, question, offer, mayIt, write, stop);
    }

    /// <summary>The same for one that is known, or for a model alone: that is one without a name.</summary>
    public async Task AnswerAsync(string from, Assistant who, AssistantQuestion question, DeviceOffer offer, Func<ToolWish, Task<bool>> mayIt, Action<AssistantLine> write, CancellationToken stop)
    {
        var said = question.Messages;
        Interlocked.Exchange(ref _asked, new()).Cancel(); // notes can wait
        var model = ModelFor(who, offer, question.Model);
        var choices = who.Choices with { Think = question.Think };
        var last = said.FindLast(m => m.Role == "user") is { } asked ? asked.Own ?? asked.Text : "";
        IReadOnlyList<ToolInfo> given = [];
        if (who.Tools is { Count: > 0 } names && model.KnowsTools)
        {
            given = [.. (await tools.ListAsync(names)).Where(t => names.Contains(t.Name))];
            if (names.Where(n => given.All(t => t.Name != n)).Select(OwnTools.TitleOf).ToList() is { Count: > 0 } lost) write(new(Lost: lost));
        }
        var first = who.Name.Length > 0 ? who.Told() : who.Choices.Instructions;
        // What was noted from this chat is told only when its beginning is not in it any more.
        try { if (who.Name.Length > 0 && Memories.Told([.. (await book.KnownAsync(who)).Where(e => e.Source != question.Chat || question.Gist is not null)], last) is { Length: > 0 } told) first += "\n\n" + told; }
        catch (Exception ex) { log($"hive: {who.Name} answers without its notes: {ex.Message}"); }
        if (Tools.RuleFor(given) is { Length: > 0 } rule) first += "\n\n" + rule;
        if (question.Gist is { } gist) first += "\n\n" + Gist.Told(gist);
        var messages = Character.WithLore([new("system", first), .. said.Select(m => m.Told())], who.Plays?.ToldOfLore([.. said.Select(m => m.Own ?? m.Text)], new()) ?? "");
        var (text, agreed, speed, read) = (new StringBuilder(), (question.Agreed ?? []).ToHashSet(), (double?)null, 0);
        var end = await Turn.RunAsync(messages, given,
            (offered, onCall) => AskModelAsync(from, model, messages, choices.For(model), choices.Thinks(model) ? thought => write(new(Thought: thought)) : null,
                piece => { text.Append(piece); write(new(Text: piece)); }, usage => (speed, read) = (usage.DecodeTokensPerSecond, usage.PromptTokens), stop, offered, onCall),
            async call =>
            {
                var step = await Turn.UseAsync(tools, who, given, agreed, call, text.ToString().Trim(), tool => mayIt(new(Guid.NewGuid().ToString("N"), tool with { Schema = "{}", Hint = null }, call.ArgumentsJson)),
                    tool => write(new(Uses: tool.FullTitle)), stop);
                text.Clear();
                write(new(Step: step));
                return step;
            });
        stop.ThrowIfCancellationRequested();
        write(new(Reason: end, Speed: speed, Read: read));
        if (who.Learns && !question.Temporary && said[^1].Role == "user") lock (_heard) if (!_heard.Any(h => h.Chat == question.Chat && h.Said == last)) _heard.Add(new(who, model, last, question.Chat, from));
        _ = NoteAsync();
    }

    async Task<string> AskModelAsync(string from, ModelInfo model, IReadOnlyList<AiChatMessage> messages, AiGenerationOptions options, Action<string>? onThought, Action<string> onText, Action<AiChatUsage> onUsage, CancellationToken stop,
        IReadOnlyList<string>? offered = null, Action<AiToolCall>? onCall = null)
    {
        var answer = new OllamaWords.Answer(onThought, onText, onUsage, onCall);
        Exception? wrong = null;
        await lender.ServeAsync(from, "POST", "/api/chat", OllamaWords.Question(model.Name, messages, options, onThought is not null, offered), frame =>
        {
            try { if (wrong is null && HiveLines.From(frame) is { } line) answer.Read(line); }
            catch (Exception ex) { wrong = ex; } // not in the hands of the engine
        }, stop);
        stop.ThrowIfCancellationRequested();
        if (wrong is not null) throw new IOException(wrong.Message, wrong);
        return answer.Reason ?? throw new IOException("The answer was cut off.");
    }

    // ------------------------------------------------------------------ notes

    sealed record Heard(Assistant Who, ModelInfo Model, string Said, string Chat, string From);

    readonly List<Heard> _heard = []; // not gone through yet. What is left when the app is closed is not noted: the chat itself is on the other device
    readonly SemaphoreSlim _noting = new(1);
    CancellationTokenSource _asked = new();

    /// <summary>Goes through what the user has written to those that take notes, until the next question.</summary>
    async Task NoteAsync()
    {
        var stop = Volatile.Read(ref _asked).Token;
        try
        {
            await Task.Delay(NotesAfter, stop);
            await _noting.WaitAsync(stop);
        }
        catch (OperationCanceledException) { return; }
        try
        {
            while (true)
            {
                Heard? next;
                lock (_heard) next = _heard.FirstOrDefault();
                if (next is null) return;
                var answer = new StringBuilder();
                await AskModelAsync(next.From, next.Model, Memories.Ask(next.Said), new() { MaxOutputTokens = 80, Strategy = "greedy", Temperature = 0 }, null, piece => answer.Append(piece), _ => { }, stop);
                if (Memories.Read(answer.ToString(), next.Said, await book.KnownAsync(next.Who)) is { Count: > 0 } notes) await book.AddAsync(MemoryBook.PlaceOf(next.Who), notes, next.Chat);
                lock (_heard) _heard.Remove(next);
            }
        }
        catch (Exception) when (stop.IsCancellationRequested) { } // the rest follows after that answer
        catch (Exception ex) { log($"hive: no notes were taken: {ex.Message}"); }
        finally { _noting.Release(); }
    }
}
