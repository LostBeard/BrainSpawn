using System.Diagnostics;
using System.Text;
using BrainSpawn.Brain;
using BrainSpawn.Web.Brain;
using SpawnDev.AI;

namespace BrainSpawn.Web.Chat;

/// <summary>The open chat. It lives as long as the page, so an answer goes on being written while the user looks at another page of the app.</summary>
public sealed class ChatSession(BrainClient brain, ChatStore store, ChatSettings settings)
{
    List<ChatMessage> _messages = [];
    CancellationTokenSource? _stop;
    string _id = NewId();

    public event Action? Changed;

    public string Id => _id;
    public IReadOnlyList<ChatMessage> Messages => _messages;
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
    public string? Unanswered => Busy || Error is not null || _messages.Count == 0 || _messages[^1].Role != "user" ? null : _noAnswer ?? "This question was not answered.";
    string? _noAnswer;

    static string NewId() => Guid.NewGuid().ToString("N");

    public async Task LoadAsync()
    {
        try { Saved = await store.ListAsync(); }
        catch (Exception ex) { Console.WriteLine($"[chats] could not be listed: {ex.Message}"); } // a private window may have no storage: chat still works
        Changed?.Invoke();
    }

    public void New()
    {
        Stop();
        (_id, Error, _noAnswer) = (NewId(), null, null);
        _messages = []; // an answer still ending keeps the old list, and saves it
        Changed?.Invoke();
    }

    public void Open(SavedChat chat)
    {
        if (chat.Id == _id) return;
        New();
        _id = chat.Id;
        _messages.AddRange(chat.Messages);
        Changed?.Invoke();
    }

    public async Task DeleteAsync(SavedChat chat)
    {
        if (chat.Id == _id) New();
        await store.DeleteAsync(chat.Id);
        Saved.RemoveAll(c => c.Id == chat.Id);
        Changed?.Invoke();
    }

    public void Stop() => _stop?.Cancel();

    public Task SendAsync(string text)
    {
        if (Busy || string.IsNullOrWhiteSpace(text)) return Task.CompletedTask;
        _messages.Add(new("user", text.Trim()));
        return AnswerAsync();
    }

    /// <summary>Asks again for the last answer, or for the one that failed.</summary>
    public Task AgainAsync()
    {
        if (Busy || _messages.Count == 0) return Task.CompletedTask;
        if (_messages[^1].Role == "assistant") _messages.RemoveAt(_messages.Count - 1);
        return AnswerAsync();
    }

    async Task AnswerAsync()
    {
        using var stop = _stop = new CancellationTokenSource();
        var (id, messages, model, text, end) = (_id, _messages, brain.Model, new StringBuilder(), "");
        AiChatUsage? usage = null;
        var (thought, clock, seconds) = (new StringBuilder(), new Stopwatch(), 0);
        (Error, _noAnswer, Writing, Thinking, ThoughtFor, Activity) = (null, null, "", null, null, ("Starting", -1));
        Changed?.Invoke();
        var watching = WatchAsync(stop, () => text.Length > 0 || thought.Length > 0);
        void Show(Action change) { if (_stop == stop && _id == id) { change(); Changed?.Invoke(); } }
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
        try
        {
            end = await brain.AskAsync(model, settings.Told(messages), settings.For(model), settings.Think(model) ? OnThought : null, OnText, u => usage = u, stop.Token);
        }
        catch (Exception) when (stop.IsCancellationRequested) { end = "stopped"; }
        catch (Exception ex)
        {
            var why = await brain.ShortOfRoomAsync(model) ?? ex.Message;
            if (_id == id) Error = why;
        }
        if (stop.IsCancellationRequested) end = "stopped";
        var mine = _id == id; // the user may have opened another chat meanwhile
        if (text.ToString().Trim() is { Length: > 0 } answer) messages.Add(new("assistant", answer, Note(model, usage, end), thought.Length > 0 ? thought.ToString() : null, seconds));
        else if (mine) _noAnswer = end switch
        {
            "stopped" => "You stopped it before the first word.",
            "length" when thought.Length > 0 => $"{model.Title} reached the length limit while it was still thinking. Ask it something smaller, or turn off Think first.",
            "length" => $"{model.Title} reached the length limit before it wrote anything.",
            _ => $"{model.Title} ended its answer before the first word. Small models do that at times.",
        };
        if (_stop == stop) _stop = null;
        stop.Cancel(); // ends the watching too
        await watching;
        if (mine) (Writing, Thinking, Activity) = (null, null, null);
        Changed?.Invoke();
        await SaveAsync(id, messages);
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

    async Task SaveAsync(string id, List<ChatMessage> messages)
    {
        var first = messages[0].Text.ReplaceLineEndings(" ");
        var chat = new SavedChat(id, first.Length > 48 ? first[..48].TrimEnd() + "..." : first, DateTime.UtcNow, [.. messages]);
        Saved.RemoveAll(c => c.Id == id);
        Saved.Insert(0, chat);
        Changed?.Invoke();
        try { await store.SaveAsync(chat); }
        catch (Exception ex) { Error = "This chat could not be saved on this device: " + ex.Message; Changed?.Invoke(); }
    }
}
