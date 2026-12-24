using System.Diagnostics;
using System.Text;
using BrainSpawn.Brain;
using BrainSpawn.Web.Brain;
using SpawnDev.AI;

namespace BrainSpawn.Web.Chat;

/// <summary>May this assistant use this tool, with these arguments?</summary>
public sealed record ToolQuestion(Assistant Who, ToolInfo Tool, string Arguments)
{
    public TaskCompletionSource<bool> Answer { get; } = new();
    public bool ForThisChat { get; private set; }

    public void Allow(bool forThisChat)
    {
        ForThisChat = forThisChat;
        Answer.TrySetResult(true);
    }

    public void Refuse() => Answer.TrySetResult(false);
}

/// <summary>The open chat. It lives as long as the page, so an answer goes on being written while the user looks at another page of the app.</summary>
public sealed class ChatSession(BrainClient brain, ChatStore store, ChatSettings settings, AssistantList assistants, MemoryBook book, IToolBox toolBox)
{
    /// <summary>What an answer goes on with when the user opens another chat meanwhile.</summary>
    sealed class OpenChat(SavedChat? saved = null, string? assistant = null)
    {
        public string? Assistant { get; } = saved?.Assistant ?? assistant;
        public string Id { get; } = saved?.Id ?? Guid.NewGuid().ToString("N");
        public ChatTree Tree { get; } = new(saved?.Messages, saved?.Last);
        public List<string> Waiting { get; } = [.. saved?.Waiting ?? []];
        public int Now { get; set; } // how many of them, from the first, were asked after a stop: nobody has to press Go on for those
        public List<string> Noted { get; } = [];
        public HashSet<string> Agreed { get; } = []; // tools the user has allowed for the rest of this chat
        public int Read { get; set; } = saved?.Read ?? 0; // how many of its messages were gone through for notes
    }

    OpenChat _chat = new();
    readonly HashSet<string> _deleted = [];
    readonly List<OpenChat> _answering = []; // the open one, and those that were left and whose answers are still ending
    CancellationTokenSource? _stop;

    public event Action? Changed;

    /// <summary>The open chat has got an answer, whole or up to the length limit.</summary>
    public event Action<ChatMessage>? Answered;

    public string Id => _chat.Id;
    /// <summary>Who answers in this chat. Null: the chosen model, as the chat settings say.</summary>
    public Assistant? With => assistants.Find(_chat.Assistant);
    /// <summary>Whether a model that can is to reason first. In a chat with an assistant it holds for that chat, until another one is opened.</summary>
    public bool Think
    {
        get => With is { } with ? _think ?? with.Choices.Think : settings.Choices.Think;
        set
        {
            if (With is null) settings.Choices = settings.Choices with { Think = value }; else _think = value;
            Changed?.Invoke();
        }
    }
    bool? _think;
    /// <summary>The chat as it is shown: one version of each message.</summary>
    public IReadOnlyList<ShownMessage> Messages => _chat.Tree.Shown;
    /// <summary>Asked while an answer was being written. They follow one by one, until an answer fails or is stopped.</summary>
    public IReadOnlyList<string> Waiting => _chat.Waiting;
    public List<SavedChat> Saved { get; private set; } = [];
    public bool Busy => _stop is not null;
    /// <summary>The answer being written. Null when none is.</summary>
    public string? Writing { get; private set; }
    /// <summary>What the model reasons before it answers, while it does. It stays until the answer is complete.</summary>
    public string? Thinking { get; private set; }
    /// <summary>How long it thought, once the answer has begun.</summary>
    public int? ThoughtFor { get; private set; }
    /// <summary>The tools used so far for the answer being written.</summary>
    public IReadOnlyList<ToolStep> Steps { get; private set; } = [];
    /// <summary>Tools it was given and could not have for its last answer.</summary>
    public IReadOnlyList<string> Lost { get; private set; } = [];
    /// <summary>A tool the assistant wants to use, and that the user has to allow first.</summary>
    public ToolQuestion? Asking { get; private set; }
    /// <summary>What happens before the first text: downloading, loading. Percent is -1 when it cannot be known.</summary>
    public (string Text, int Percent)? Activity { get; private set; }
    public string? Error { get; private set; }
    /// <summary>What the assistant has noted since the last question.</summary>
    public IReadOnlyList<AiMemoryEntry> Noted => _chat.Noted.Count == 0 ? [] : [.. book.Of(_chat.Assistant).Where(e => _chat.Noted.Contains(e.Id))];
    /// <summary>It is going through what the user has written.</summary>
    public bool Noting => _noting is not null;
    /// <summary>Why the last question has no answer, when nothing failed. Null when it has one, or is being answered. A saved chat may end so too.</summary>
    public string? Unanswered => Busy || Error is not null || Messages.Count == 0 ? null : _noAnswer ?? (Messages[^1].Message.Role == "user" ? "This question was not answered." : null);
    string? _noAnswer;

    public async Task LoadAsync()
    {
        try { Saved = await store.ListAsync(); }
        catch (Exception ex) { Console.WriteLine($"[chats] could not be listed: {ex.Message}"); } // a private window may have no storage: chat still works
        assistants.Changed += OnAssistants;
        await assistants.LoadAsync();
        OnAssistants();
    }

    /// <summary>The one of the open chat may have been changed, or deleted.</summary>
    void OnAssistants()
    {
        brain.Prefer(With?.Model);
        Changed?.Invoke();
    }

    public void New() => Show(new());

    /// <summary>A new chat with an assistant.</summary>
    public void Begin(Assistant with) => Show(new(assistant: with.Id));

    public void Open(SavedChat chat)
    {
        if (chat.Id != Id) Show(_answering.Find(c => c.Id == chat.Id) ?? new(chat));
    }

    void Show(OpenChat chat)
    {
        Stop(); // an answer still ending keeps its own chat, and saves it
        (_chat, _think, Error, _noAnswer, Writing, Thinking, Activity) = (chat, null, null, null, null, null, null);
        Lost = [];
        brain.Prefer(With?.Model);
        NoteWhileIdle();
        Changed?.Invoke();
    }

    public async Task DeleteAsync(SavedChat chat)
    {
        _deleted.Add(chat.Id); // an answer being written would save it again
        if (chat.Id == Id) New();
        Saved.RemoveAll(c => c.Id == chat.Id);
        Changed?.Invoke();
        await store.DeleteAsync(chat.Id);
    }

    public void Stop()
    {
        _stop?.Cancel();
        _chat.Now = 0;
    }

    /// <summary>Asks, or lets it wait until the answer being written is complete.</summary>
    public Task SendAsync(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return Task.CompletedTask;
        if (!Busy) return AskAsync(text, _chat.Tree.Last);
        if (_stop!.IsCancellationRequested) _chat.Waiting.Insert(_chat.Now++, text.Trim()); // that answer takes a moment to end, and may be another chat's
        else _chat.Waiting.Add(text.Trim());
        Changed?.Invoke();
        return Task.CompletedTask;
    }

    /// <summary>Asks the first of those that wait.</summary>
    public Task NextAsync()
    {
        if (Busy || _chat.Waiting.Count == 0) return Task.CompletedTask;
        _chat.Now = 0;
        var text = _chat.Waiting[0];
        _chat.Waiting.RemoveAt(0);
        return AskAsync(text, _chat.Tree.Last);
    }

    public Task ForgetAsync(int waiting)
    {
        _chat.Waiting.RemoveAt(waiting);
        if (waiting < _chat.Now) _chat.Now--;
        Changed?.Invoke();
        return Busy ? Task.CompletedTask : SaveAsync(_chat, false); // an answer saves it when it ends
    }

    /// <summary>Asks something else in the place of a question. The first one stays, with what followed it.</summary>
    public Task EditAsync(int index, string text) => Busy || string.IsNullOrWhiteSpace(text) ? Task.CompletedTask : AskAsync(text, _chat.Tree.Before(index));

    /// <summary>Shows another version of a message, and what followed that one.</summary>
    public Task TurnToAsync(int version)
    {
        if (Busy) return Task.CompletedTask;
        _chat.Tree.Show(version);
        (Error, _noAnswer) = (null, null);
        Changed?.Invoke();
        return SaveAsync(_chat, false);
    }

    Task AskAsync(string text, int after)
    {
        _chat.Tree.Add(new("user", text.Trim()), after);
        return AnswerAsync();
    }

    /// <summary>Asks again for the last answer, or for the one that failed. The first answer stays beside the new one.</summary>
    public Task AgainAsync()
    {
        if (Busy || Messages.Count == 0) return Task.CompletedTask;
        if (Messages[^1] is not { Message.Role: "assistant" } answer) return AnswerAsync();
        _chat.Tree.EndAt(_chat.Tree.Before(answer.Index));
        return AnswerAsync(answer.Index);
    }

    /// <param name="instead">The answer shown until now. It comes back when there is no new one.</param>
    async Task AnswerAsync(int? instead = null)
    {
        using var stop = _stop = new CancellationTokenSource();
        var (chat, question, model, text, end) = (_chat, _chat.Tree.Last, brain.Model, new StringBuilder(), "");
        AiChatUsage? usage = null;
        var (who, first, choices) = (With, With?.Told() ?? settings.Choices.Instructions, (With?.Choices ?? settings.Choices) with { Think = Think });
        _answering.Add(chat);
        chat.Noted.Clear();
        var (thought, clock, seconds, failed, steps) = (new StringBuilder(), new Stopwatch(), 0, false, new List<ToolStep>());
        (Error, _noAnswer, Writing, Thinking, ThoughtFor, Activity, Steps) = (null, null, "", null, null, ("Starting", -1), []);
        Changed?.Invoke();
        var watching = WatchAsync(stop, () => text.Length > 0 || thought.Length > 0);
        void Show(Action change) { if (_stop == stop && _chat == chat) { change(); Changed?.Invoke(); } }
        void OnThought(string piece)
        {
            clock.Start();
            thought.Append(piece);
            Show(() => (Thinking, Activity) = (thought.ToString(), null));
        }
        void OnText(string piece)
        {
            if (text.Length == 0 && thought.Length > 0) seconds = Math.Max(1, (int)Math.Round(clock.Elapsed.TotalSeconds));
            text.Append(piece);
            Show(() => (Writing, ThoughtFor, Activity) = (text.ToString(), seconds, null));
        }
        if (instead is null) await SaveAsync(chat); // a question is not lost when the app is closed before its answer
        _noting?.Cancel();
        await _notes; // the engine does one thing after the other, and an answer comes before notes
        try
        {
            // The engine has nothing of this chat yet, so going through the others with this assistant first costs only its own time. What was said there is known here then.
            if (who is { Learns: true } && _engineHas != chat) await NoteAsync(model, chat, stop.Token);
            _engineHas = chat;
            if (who is not null) first += await RememberedAsync(who, chat);
            List<ToolInfo> given = [];
            if (who?.Tools is { Count: > 0 } names && model.KnowsTools)
            {
                given = [.. (await toolBox.ListAsync(names)).Where(t => names.Contains(t.Name))]; // the first time, their servers are started or asked now
                Show(() => Lost = [.. names.Where(n => given.All(t => t.Name != n))]);
            }
            if (given.Count > 0) first += "\n\n" + Tools.Rule;
            var messages = chat.Tree.Shown.Select(m => m.Message).After(first);
            var calls = new List<AiToolCall>();
            for (var round = 0; ; round++)
            {
                var offered = round < Tools.MostRounds && given.Count > 0 ? given.Select(Tools.Definition).ToList() : null; // at last it has to answer
                end = await brain.AskAsync(model, messages, choices.For(model), choices.Thinks(model) ? OnThought : null, OnText, u => usage = u, stop.Token, offered, calls.Add);
                if (calls.Count == 0 || offered is null) break;
                foreach (var call in calls)
                {
                    var step = await StepAsync(chat, who!, given, call, text.ToString().Trim(), stop.Token);
                    text.Clear();
                    steps.Add(step);
                    messages.AddRange(Tools.Told(step));
                    Show(() => (Steps, Writing, Activity) = ([.. steps], "", ("Reading", -1)));
                }
                calls.Clear();
            }
        }
        catch (Exception) when (stop.IsCancellationRequested) { end = "stopped"; }
        catch (Exception ex)
        {
            var why = await brain.ShortOfRoomAsync(model) ?? ex.Message;
            failed = true;
            if (_chat == chat) Error = why;
        }
        if (stop.IsCancellationRequested) end = "stopped";
        var mine = _chat == chat; // the user may have opened another chat meanwhile
        var answer = text.ToString().Trim();
        if (answer.Length > 0) chat.Tree.Add(new("assistant", answer, Note(model, usage, end), thought.Length > 0 ? thought.ToString() : null, seconds, Steps: steps.Count > 0 ? steps : null), question);
        else if (instead is { } before) chat.Tree.EndAt(before);
        if (answer.Length > 0 && mine && !failed && end != "stopped") Answered?.Invoke(chat.Tree.Shown[^1].Message);
        if (answer.Length == 0 && mine) _noAnswer = end switch
        {
            "stopped" => "You stopped it before the first word.",
            "length" when thought.Length > 0 => $"{model.Title} reached the length limit while it was still thinking. Ask it something smaller, or turn off Think first.",
            "length" => $"{model.Title} reached the length limit before it wrote anything.",
            _ => $"{model.Title} ended its answer before the first word. Small models do that at times.",
        };
        if (_stop == stop) _stop = null;
        _answering.Remove(chat);
        stop.Cancel(); // ends the watching too
        await watching;
        if (mine) (Writing, Thinking, Activity, Steps) = (null, null, null, []);
        Changed?.Invoke();
        await SaveAsync(chat);
        if (_chat.Now > 0 || answer.Length > 0 && end != "stopped" && !failed && _chat == chat) await NextAsync();
        _model = model;
        NoteWhileIdle();
    }

    /// <summary>In characters. The engine keeps one text in its memory: after taking notes it reads the open chat again, which nobody notices in a short one.</summary>
    const int Short = 2000;

    CancellationTokenSource? _noting;
    Task _notes = Task.CompletedTask;
    ModelInfo? _model; // in memory, as far as this page knows
    OpenChat? _engineHas;

    /// <summary>While nothing is being asked, notes are taken with the model that is in memory anyway. A question interrupts that.</summary>
    void NoteWhileIdle()
    {
        if (!Busy && _notes.IsCompleted && _model is { } model && NextToRead(model, null) is not null) _notes = WorkAsync();
        async Task WorkAsync()
        {
            using var stop = _noting = new CancellationTokenSource();
            Changed?.Invoke();
            await NoteAsync(model, null, stop.Token);
            _noting = null;
            Changed?.Invoke();
        }
    }

    /// <summary>What it knows of the user, except from this chat: that is in the chat itself.</summary>
    async Task<string> RememberedAsync(Assistant who, OpenChat chat)
    {
        try { return Memories.Told([.. (await book.ReadAsync(who.Id)).Where(e => e.Source != chat.Id)], chat.Tree.Shown[^1].Message.Text) is { Length: > 0 } told ? "\n\n" + told : ""; }
        catch (Exception ex) { Console.WriteLine($"[memory] {who.Name} answers without it: {ex.Message}"); return ""; } // its page says what is wrong
    }

    /// <summary>The next message to go through for notes. Null when there is none.</summary>
    /// <param name="before">The others with its assistant only, because this one is about to be answered. Null: all, but a long one only after the user has left it.</param>
    (OpenChat Chat, Assistant Who, int Index)? NextToRead(ModelInfo model, OpenChat? before)
    {
        foreach (var saved in Enumerable.Reverse(Saved)) // the oldest first
        {
            if (assistants.Find(saved.Assistant) is not { Learns: true } who) continue;
            if (before is not null ? saved.Assistant != before.Assistant || saved.Id == before.Id : who.Model is { } own && own != model.Name) continue;
            var chat = saved.Id == Id ? _chat : _answering.Find(c => c.Id == saved.Id) ?? new(saved);
            if (before is null && chat == _chat && chat.Tree.Shown.Sum(m => m.Message.Text.Length) > Short) continue;
            for (var i = Math.Max(chat.Read, saved.Read); i < chat.Tree.All.Count; i++) if (chat.Tree.All[i].Role == "user") return (chat, who, i);
        }
        return null;
    }

    /// <summary>Lets the model go through what the user has written. How far it came is saved with each chat, so nothing is lost when the app is closed.</summary>
    async Task NoteAsync(ModelInfo model, OpenChat? before, CancellationToken stop)
    {
        try
        {
            while (!stop.IsCancellationRequested && NextToRead(model, before) is var (chat, who, index))
            {
                var (said, answer) = (chat.Tree.All[index].Text, new StringBuilder());
                if (chat.Tree.Shown.Any(m => m.Index == index)) // what the user has put something else for does not count
                {
                    _engineHas = null;
                    await brain.AskAsync(model, Memories.Ask(said), new() { MaxOutputTokens = 80, Strategy = "greedy", Temperature = 0 }, null, piece => answer.Append(piece), _ => { }, stop);
                    if (stop.IsCancellationRequested) return;
                    if (Memories.Read(answer.ToString(), said, await book.ReadAsync(who.Id)) is { Count: > 0 } notes) chat.Noted.AddRange(await book.AddAsync(who.Id, notes, chat.Id));
                }
                chat.Read = index + 1;
                await SaveAsync(chat, false);
            }
        }
        catch (Exception) when (stop.IsCancellationRequested) { }
        catch (Exception ex) { Console.WriteLine($"[memory] no notes were taken: {ex.Message}"); } // the chat goes on without, and they are tried again later
    }

    /// <summary>Notes a message as it is, because the user says so.</summary>
    public async Task RememberAsync(ShownMessage shown)
    {
        if (With is not { } who) return;
        const string Start = "The user said: ";
        var (text, most) = (shown.Message.Text.ReplaceLineEndings(" "), Memories.LongestNote - Start.Length);
        try { _chat.Noted.AddRange(await book.AddAsync(who.Id, [Start + (text.Length > most ? text[..(most - 3)] + "..." : text)], _chat.Id)); }
        catch (Exception ex) { Error = "That could not be noted: " + ex.Message; }
        Changed?.Invoke();
    }

    /// <summary>Takes back a note.</summary>
    public async Task ForgetAsync(AiMemoryEntry note)
    {
        if (_chat.Assistant is not { } id) return;
        try { await book.ForgetAsync(id, note.Id); }
        catch (Exception ex) { Error = "That could not be taken back: " + ex.Message; }
        Changed?.Invoke();
    }

    /// <summary>Does what the model asks for, if it may.</summary>
    async Task<ToolStep> StepAsync(OpenChat chat, Assistant who, List<ToolInfo> given, AiToolCall call, string before, CancellationToken stop)
    {
        var tool = given.Find(t => t.Name == call.Name);
        var decision = Tools.Decide(call.Name, given, who.Permission, chat.Agreed);
        if (decision == ToolDecision.Ask && !await AskUserAsync(chat, new(who, tool!, call.ArgumentsJson), stop)) return Step(new("The user did not allow this. Go on without it.", Failed: true));
        if (decision == ToolDecision.Refuse) return Step(new($"There is no tool named {call.Name}. You cannot do this. Say so.", Failed: true));
        if (chat == _chat) { Activity = ($"Using {tool!.FullTitle}", -1); Changed?.Invoke(); }
        return Step(await toolBox.UseAsync(call.Name, call.ArgumentsJson, stop));

        ToolStep Step(ToolResult result) => new(call.Name, tool?.FullTitle ?? call.Name, call.ArgumentsJson, Tools.Tame(result.Text), result.Failed, before.Length > 0 ? before : null);
    }

    async Task<bool> AskUserAsync(OpenChat chat, ToolQuestion question, CancellationToken stop)
    {
        if (chat != _chat) return false; // nobody is there to ask
        Asking = question;
        Changed?.Invoke();
        try
        {
            var yes = await question.Answer.Task.WaitAsync(stop);
            if (yes && question.ForThisChat) chat.Agreed.Add(question.Tool.Name);
            return yes;
        }
        finally { Asking = null; }
    }

    static string Note(ModelInfo model, AiChatUsage? usage, string end) => string.Join(" · ", new[]
    {
        model.Title,
        end != "stopped" && usage?.DecodeTokensPerSecond is { } speed ? $"{speed:0} tokens/s" : null,
        end switch { "stopped" => "stopped", "length" => "ended at the length limit", _ => null },
    }.Where(s => s is not null));

    /// <summary>Until the first text arrives, says what the engine is busy with: the first question to a model downloads and loads it.</summary>
    async Task WatchAsync(CancellationTokenSource stop, Func<bool> started)
    {
        while (!stop.IsCancellationRequested && !started())
        {
            var progress = await brain.ProgressAsync();
            if (_stop != stop || started()) return;
            Activity = progress ?? ("Reading", -1);
            Changed?.Invoke();
            try { await Task.Delay(400, stop.Token); } catch (OperationCanceledException) { }
        }
    }

    /// <param name="moved">It becomes the newest in the list.</param>
    async Task SaveAsync(OpenChat open, bool moved = true)
    {
        if (_deleted.Contains(open.Id)) return;
        var (first, at) = (open.Tree.Shown[0].Message.Text.ReplaceLineEndings(" "), Saved.FindIndex(c => c.Id == open.Id));
        var chat = new SavedChat(open.Id, first.Length > 48 ? first[..48].TrimEnd() + "..." : first, moved || at < 0 ? DateTime.UtcNow : Saved[at].Updated, [.. open.Tree.All], open.Tree.Last, [.. open.Waiting], open.Assistant, Math.Max(open.Read, at < 0 ? 0 : Saved[at].Read));
        if (at >= 0) Saved.RemoveAt(at);
        Saved.Insert(moved || at < 0 ? 0 : at, chat);
        Changed?.Invoke();
        try { await store.SaveAsync(chat); }
        catch (Exception ex) { Error = "This chat could not be saved on this device: " + ex.Message; Changed?.Invoke(); }
    }
}
