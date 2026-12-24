using System.Diagnostics;
using System.Text;
using BrainSpawn.Brain;
using BrainSpawn.Web.Brain;
using SpawnDev.AI;

namespace BrainSpawn.Web.Chat;

/// <summary>The open chat. It lives as long as the page, so an answer goes on being written while the user looks at another page of the app.</summary>
public sealed class ChatSession(BrainClient brain, ChatStore store, ChatSettings settings, AssistantList assistants)
{
    /// <summary>What an answer goes on with when the user opens another chat meanwhile.</summary>
    sealed class OpenChat(SavedChat? saved = null, string? assistant = null)
    {
        public string? Assistant { get; } = saved?.Assistant ?? assistant;
        public string Id { get; } = saved?.Id ?? Guid.NewGuid().ToString("N");
        public ChatTree Tree { get; } = new(saved?.Messages, saved?.Last);
        public List<string> Waiting { get; } = [.. saved?.Waiting ?? []];
    }

    OpenChat _chat = new();
    readonly HashSet<string> _deleted = [];
    readonly List<OpenChat> _answering = []; // the open one, and those that were left and whose answers are still ending
    CancellationTokenSource? _stop;

    public event Action? Changed;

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
    /// <summary>What happens before the first text: downloading, loading. Percent is -1 when it cannot be known.</summary>
    public (string Text, int Percent)? Activity { get; private set; }
    public string? Error { get; private set; }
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
        brain.Prefer(With?.Model);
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

    public void Stop() => _stop?.Cancel();

    /// <summary>Asks, or lets it wait until the answer being written is complete.</summary>
    public Task SendAsync(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return Task.CompletedTask;
        if (!Busy) return AskAsync(text, _chat.Tree.Last);
        _chat.Waiting.Add(text.Trim());
        Changed?.Invoke();
        return Task.CompletedTask;
    }

    /// <summary>Asks the first of those that wait.</summary>
    public Task NextAsync()
    {
        if (Busy || _chat.Waiting.Count == 0) return Task.CompletedTask;
        var text = _chat.Waiting[0];
        _chat.Waiting.RemoveAt(0);
        return AskAsync(text, _chat.Tree.Last);
    }

    public Task ForgetAsync(int waiting)
    {
        _chat.Waiting.RemoveAt(waiting);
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
        var (first, choices) = (With?.Told() ?? settings.Choices.Instructions, (With?.Choices ?? settings.Choices) with { Think = Think });
        _answering.Add(chat);
        var (thought, clock, seconds, failed) = (new StringBuilder(), new Stopwatch(), 0, false);
        (Error, _noAnswer, Writing, Thinking, ThoughtFor, Activity) = (null, null, "", null, null, ("Starting", -1));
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
        try
        {
            end = await brain.AskAsync(model, chat.Tree.Shown.Select(m => m.Message).After(first), choices.For(model), choices.Thinks(model) ? OnThought : null, OnText, u => usage = u, stop.Token);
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
        if (answer.Length > 0) chat.Tree.Add(new("assistant", answer, Note(model, usage, end), thought.Length > 0 ? thought.ToString() : null, seconds), question);
        else if (instead is { } before) chat.Tree.EndAt(before);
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
        if (mine) (Writing, Thinking, Activity) = (null, null, null);
        Changed?.Invoke();
        await SaveAsync(chat);
        if (answer.Length > 0 && end != "stopped" && !failed && _chat == chat) await NextAsync();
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
        var chat = new SavedChat(open.Id, first.Length > 48 ? first[..48].TrimEnd() + "..." : first, moved || at < 0 ? DateTime.UtcNow : Saved[at].Updated, [.. open.Tree.All], open.Tree.Last, [.. open.Waiting], open.Assistant);
        if (at >= 0) Saved.RemoveAt(at);
        Saved.Insert(moved || at < 0 ? 0 : at, chat);
        Changed?.Invoke();
        try { await store.SaveAsync(chat); }
        catch (Exception ex) { Error = "This chat could not be saved on this device: " + ex.Message; Changed?.Invoke(); }
    }
}
