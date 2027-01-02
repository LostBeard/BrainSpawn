using System.Diagnostics;
using System.Text;
using BrainSpawn.Brain;
using BrainSpawn.Hive;
using BrainSpawn.Web.Brain;
using SpawnDev.AI;

namespace BrainSpawn.Web.Chat;

/// <summary>May this assistant use this tool, with these arguments?</summary>
/// <param name="Who">Null: no assistant, but the user has begun a research.</param>
public sealed record ToolQuestion(Assistant? Who, ToolInfo Tool, string Arguments)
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
public sealed class ChatSession(BrainClient brain, ChatStore store, FileShelf shelf, PictureShelf pictures, ChatSettings settings, AssistantList assistants, MemoryBook book, IToolBox toolBox, IWebPages pages, Coaching coaching, Library library, ProjectList projects, SkillFinder finder, FileFinder passages, SkillList skills, ICodeRunner programs)
{
    /// <summary>What an answer goes on with when the user opens another chat meanwhile.</summary>
    sealed class OpenChat(SavedChat? saved = null, string? assistant = null, ChatGroup? group = null)
    {
        public string? Assistant { get; } = saved?.Assistant ?? assistant;
        public ChatGroup? Group { get; set; } = saved?.Group ?? group;
        public List<string> Turns { get; } = []; // in a group: the ids of those who are still to speak
        public HashSet<string> Away { get; } = []; // and of those the others went on without, while their device is away
        public string Id { get; } = saved?.Id ?? Guid.NewGuid().ToString("N");
        public bool Temporary { get; set; } // nothing of it is saved
        public string? Project { get; set; } = saved?.Project;
        public ChatTree Tree { get; } = new(saved?.Messages, saved?.Last);
        public List<WaitingQuestion> Waiting { get; } = [.. (saved?.Waiting ?? []).Select((text, i) => new WaitingQuestion(text, saved!.WaitingPictures?.ElementAtOrDefault(i), Skill: saved.WaitingSkills?.ElementAtOrDefault(i)))];
        public List<ChatPicture> Attached { get; } = []; // to the question that is being written
        public int Now { get; set; } // how many of them, from the first, were asked after a stop: nobody has to press Go on for those
        public List<string> Noted { get; } = [];
        public Dictionary<string, HashSet<string>> Agreed { get; } = []; // the tools each of them may use for the rest of this chat
        public int Read { get; set; } = saved?.Read ?? 0; // how many of its messages were gone through for notes
        public List<AddedFile> Files { get; } = [.. saved?.Files ?? []];
        public double Weight { get; set; } = saved?.Weight is > 0 and var weight ? weight : 1; // how many tokens the engine has counted for each one we did
        public int First { get; set; } = saved?.First ?? 0; // what the model was told before the chat, with its tools, as we count
    }

    OpenChat _chat = new();
    readonly HashSet<string> _deleted = [];
    readonly List<OpenChat> _answering = []; // the open one, and those that were left and whose answers are still ending
    CancellationTokenSource? _stop;

    public event Action? Changed;

    /// <summary>The open chat has got an answer, whole or up to the length limit.</summary>
    public event Action<ChatMessage>? Answered;

    public string Id => _chat.Id;
    /// <summary>The one who answers in this chat. Null: the chosen model, as the chat settings say, or a <see cref="Group"/>.</summary>
    public Assistant? With => _chat.Group is null ? assistants.Find(_chat.Assistant) : null;
    /// <summary>Several assistants, and what they are here for. Null too when all of them have been deleted: then the chosen model goes on.</summary>
    public ChatGroup? Group => Members.Count > 0 ? _chat.Group : null;
    /// <summary>Those who answer in this chat, in the order in which they speak.</summary>
    public IReadOnlyList<Assistant> Members => MembersOf(_chat.Assistant, _chat.Group);
    IReadOnlyList<Assistant> MembersOf(string? assistant, ChatGroup? group) => [.. (group?.Members ?? [assistant!]).Select(assistants.Find).OfType<Assistant>()];
    /// <summary>In a group: who is answering, or who comes next when an answer was stopped or failed.</summary>
    public Assistant? Speaker => Group is null ? null : Members.FirstOrDefault(m => m.Id == _chat.Turns.FirstOrDefault());
    /// <summary>The model one of them answers with. In a group each keeps its own.</summary>
    public ModelInfo ModelOf(Assistant? who) => _chat.Group is null ? brain.Model : brain.Find(who?.Model) ?? brain.Chosen;
    /// <summary>Whether it is shown the pictures of the chat. One that lives on another device answers there, with a model of that device.</summary>
    public bool Sees(Assistant who) => SeesWith(who, ModelOf(who));
    bool SeesWith(Assistant who, ModelInfo model) => who.On is null ? brain.Sees(model) : who.TakesPictures && (model.On == who.On ? model : brain.Find(who.Model)) is { } there && brain.Sees(there);
    /// <summary>Every model that this chat needs.</summary>
    public IReadOnlyList<ModelInfo> Models => Group is null ? [brain.Model] : [.. Members.Select(ModelOf).DistinctBy(m => m.Name)];
    /// <summary>The models that this question needs: of a group, only those whom it asks.</summary>
    public IReadOnlyList<ModelInfo> ModelsFor(string text) => Group is null ? Models : [.. GroupTalk.Asked(text, Members).Select(ModelOf).DistinctBy(m => m.Name)];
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

    /// <summary>The next question is to be answered with a research on the web. It counts for that one only.</summary>
    public bool Researches { get => _researches && CanResearch; set { _researches = value; Changed?.Invoke(); } }
    bool _researches;
    /// <summary>What it finds is told in the words of a tool, so the model has to know those. An assistant of another device does everything there.</summary>
    public bool CanResearch => Group is null && With?.On is null && brain.Model.KnowsTools;
    bool TakeResearch() { var wanted = Researches; _researches = false; return wanted; }

    /// <summary>How the next question is to be answered. It counts for that one only.</summary>
    public Skill? Skill { get => _skill; set { _skill = value; Changed?.Invoke(); } }
    Skill? _skill;
    SkillUse? TakeSkill() { var chosen = _skill; _skill = null; return chosen is null ? null : new(chosen.Name, chosen.Text); }

    /// <summary>The chat as it is shown: one version of each message.</summary>
    public IReadOnlyList<ShownMessage> Messages => _chat.Tree.Shown;
    /// <summary>Asked while an answer was being written. They follow one by one, until an answer fails or is stopped.</summary>
    public IReadOnlyList<WaitingQuestion> Waiting => _chat.Waiting;
    /// <summary>The pictures that the next question will show.</summary>
    public IReadOnlyList<ChatPicture> Attached => _chat.Attached;
    /// <summary>Who could not see the pictures of the chat, and got its text alone: the model that answered last, or those of a group.</summary>
    public IReadOnlyList<string> Unseen { get; private set; } = [];
    /// <summary>What each question is looked up in.</summary>
    public IReadOnlyList<AddedFile> Files => _chat.Files;

    /// <summary>The one that the open chat belongs to.</summary>
    public Project? Project => projects.Find(_chat.Project);

    /// <summary>What each question is looked up in: the files of its project, and its own.</summary>
    List<AddedFile> FilesOf(OpenChat chat) => [.. projects.Find(chat.Project)?.Files ?? [], .. chat.Files];

    /// <summary>The tables of the open chat, for a program that the user runs. Null: there are none.</summary>
    public async Task<string?> RowsAsync() => await CodeTool.RowsAsync(await shelf.TablesAsync(FilesOf(_chat)), shelf.Pause);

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
    /// <summary>Who had to do without them.</summary>
    public string? LostBy { get; private set; }

    /// <summary>What the user has to know when the model may not see the beginning of the last message, because there is too much of it.</summary>
    public string? TooLong { get; private set; }
    /// <summary>The same for a text that is still being written, so that it can be changed before it is sent. Null: it fits, or how much the model reads is not known yet.</summary>
    public string? WouldBeTooLong(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var asked = Gist.Tokens(text) + Gist.Tokens(With?.Told(settings.Me) ?? settings.Choices.Instructions) + Gist.Tokens(Project?.Told ?? "");
        return Models.Where(m => brain.KnowsWhatItReads(m) && IsTooLong(asked, _chat, brain.ReadsAtOnce(m))).MinBy(brain.ReadsAtOnce) is { } model ? TooLongFor(model) : null;
    }

    // Earlier messages can be shortened, the last one cannot: of what is too long the engine reads only the end. It leaves the answer at least an eighth.
    static bool IsTooLong(int tokens, OpenChat chat, int context) => tokens * chat.Weight > context - context / 8;
    string TooLongFor(ModelInfo model) => $"Your message may be too long for {model.Title}, which can read about {ModelInfo.Words(brain.ReadsAtOnce(model))} words at once. If it is, the beginning gets cut off. Try sending it in parts{(!brain.Grows(model) && brain.ReadsAtOnce(model) < model.LongestChat ? ", or choose a longer chat in this model's settings on the Models page" : "")}.";

    /// <summary>How much of what the model can read at once this chat takes. Null: there is no chat yet, or nobody knows how much that is. In a group it is the one who can read least.</summary>
    public ChatFill? Filled
    {
        get
        {
            if (Messages.Count == 0 || With is { On: not null } || Models.Where(brain.KnowsWhatItReads).MinBy(brain.ReadsAtOnce) is not { } model) return null;
            var now = (Messages, model, brain.ReadsAtOnce(model), _chat.Weight, _chat.First);
            if (_filled is var (of, fill) && of == now) return fill; // the page asks each time it is drawn
            var (before, since) = Messages.Select(m => m.Message).ToList().InShort();
            var used = (_chat.First + (before is null ? 0 : Gist.Tokens(Gist.Told(before))) + since.Sum(m => m.Size(brain.PixelsFor(model)))) * _chat.Weight;
            var room = now.Item3 - Math.Min((With?.Choices ?? settings.Choices).For(model).MaxOutputTokens, now.Item3 / 4); // as in Gist.Cut: the rest is for the answer
            _filled = (now, fill = new(model, now.Item3, (int)Math.Clamp(used * 100 / Math.Max(1, room), 0, 100), before is not null));
            return fill;
        }
    }
    ((IReadOnlyList<ShownMessage>, ModelInfo, int, double, int) Of, ChatFill Fill)? _filled;

    /// <summary>A tool the assistant wants to use, and that the user has to allow first.</summary>
    public ToolQuestion? Asking { get; private set; }

    /// <summary>What the assistant wants to know from the user before it goes on. Only in the chat it belongs to.</summary>
    public ChoiceQuestion? Question => _question is { } open && open.Chat == _chat ? open.Question : null;
    (OpenChat Chat, ChoiceQuestion Question, TaskCompletionSource<string?> Answer)? _question;

    /// <param name="answer">Null: the user does not want to say.</param>
    public void Answer(string? answer) => _question?.Answer.TrySetResult(answer);

    async Task<string?> AskChoiceAsync(OpenChat chat, ChoiceQuestion question, CancellationToken stop)
    {
        if (chat != _chat) return null; // nobody is there to ask
        var answer = new TaskCompletionSource<string?>();
        _question = (chat, question, answer);
        Changed?.Invoke();
        try { return await answer.Task.WaitAsync(stop); }
        finally
        {
            _question = null;
            Changed?.Invoke();
        }
    }
    /// <summary>What happens before the first text: downloading, loading. Percent is -1 when it cannot be known.</summary>
    public (string Text, int Percent)? Activity { get; private set; }

    /// <summary>The model that writes, with its device, when the hive has chosen that.</summary>
    public string? Writer { get; private set; }
    public string? Error { get; private set; }
    /// <summary>What the assistant has noted since the last question.</summary>
    public IReadOnlyList<AiMemoryEntry> Noted => _chat.Noted.Count == 0 ? [] : [.. Places.SelectMany(book.Of).Where(e => _chat.Noted.Contains(e.Id)).DistinctBy(e => e.Text)];
    /// <summary>Where a note from this chat can be.</summary>
    IEnumerable<string> Places => [.. Members.Select(m => m.Id), Memories.Shared, .. Project is { } project ? [project.Id] : Array.Empty<string>()];
    /// <summary>Who keeps a message that the user wants to be remembered, in words. Null: nobody can.</summary>
    public string? Keeper => Temporary ? null : Project is not null ? "Remember it in this project's later chats"
        : Members is { Count: > 0 } who && who.All(m => m.On is null) ? $"{(who.Count == 1 ? $"{who[0].Name} remembers" : "They remember")} it in later chats" : null;
    /// <summary>It is going through what the user has written.</summary>
    public bool Noting => _noting is not null;
    /// <summary>Why the last question has no answer, when nothing failed. Null when it has one, or is being answered. A saved chat may end so too.</summary>
    public string? Unanswered => Busy || Error is not null || Messages.Count == 0 ? null : _noAnswer ?? (Messages[^1].Message.Role == "user" ? "This question wasn't answered." : null);
    string? _noAnswer;

    public async Task LoadAsync()
    {
        var (lost, again) = (Underway.Take(), Underway.TakeAgain()); // before anything new is asked
        lost = again ?? lost;
        await projects.LoadAsync(); // a chat that opens knows its files then
        try { Saved = await store.ListAsync(); }
        catch (Exception ex) { Console.WriteLine($"[chats] could not be listed: {ex.Message}"); } // a private window may have no storage: chat still works
        if (lost is not null && Messages.Count == 0 && !Busy && Saved.Find(c => c.Id == lost) is { } unanswered)
        {
            Open(unanswered);
            if (Messages is [.., { Message.Role: "user" }]) _noAnswer = "BrainSpawn started again before this was answered. If you didn't do that, your device may have run out of memory. A smaller model needs less.";
        }
        projects.Changed += () => Changed?.Invoke();
        assistants.Changed += OnAssistants;
        await assistants.LoadAsync();
        OnAssistants();
        if (again is not null && _noAnswer is not null && !Busy && await brain.AgreedAsync(brain.Model)) await RetryAsync();
    }

    /// <summary>The one of the open chat may have been changed, or deleted.</summary>
    void OnAssistants()
    {
        brain.Prefer(With?.Model);
        Changed?.Invoke();
    }

    public void New() { Show(new()); WarmUpFirst(); }

    /// <summary>A new chat with an assistant.</summary>
    /// <param name="project">The one it belongs to.</param>
    public void Begin(Assistant with, Project? project = null)
    {
        var chat = new OpenChat(assistant: with.Id) { Project = project?.Id };
        if (with.Plays is { Greetings.Count: > 0 } plays)
        {
            foreach (var greeting in plays.Greetings) chat.Tree.Add(new("assistant", plays.Filled(greeting, settings.Me.Called)), -1); // the others are versions of the first
            chat.Tree.EndAt(0);
        }
        Show(chat);
        WarmUpFirst();
    }

    /// <summary>A new chat in a project.</summary>
    public void Begin(Project project)
    {
        Show(new() { Project = project.Id });
        WarmUpFirst();
    }

    /// <summary>The chat belongs to this project from the next question on. Null: to none.</summary>
    public Task MoveAsync(SavedChat saved, Project? project)
    {
        var chat = saved.Id == Id ? _chat : _answering.Find(c => c.Id == saved.Id) ?? new(saved);
        chat.Project = project?.Id;
        return SaveAsync(chat, false);
    }

    /// <summary>The user has not written anything in it yet. A character may have greeted them.</summary>
    public bool Fresh => _chat.Tree.All.All(m => m.Role != "user");

    /// <summary>The open chat is not saved. It is not in the list either, so nobody takes notes from it, and it is gone with its files and pictures once another chat is open or the app is closed.</summary>
    public bool Temporary => _chat.Temporary;

    /// <summary>A new chat that is not saved.</summary>
    public void BeginTemporary() { New(); _ = KeepAsync(false); }

    /// <summary>Why this chat cannot be a temporary one. Null: it can.</summary>
    public string? NoTemporary => Members.FirstOrDefault(m => m is { On: not null, Forgets: false }) is { } who ? TakesNotes(who) : null;

    static string TakesNotes(Assistant who) => $"{who.Name} could take notes of a temporary chat on {who.Place}. That needs a newer version of BrainSpawn there.";

    /// <summary>Whether the open chat is saved. One that is saved already stays so.</summary>
    public Task KeepAsync(bool keep)
    {
        if (!keep && (!Fresh || NoTemporary is not null)) return Task.CompletedTask;
        _chat.Temporary = !keep;
        Changed?.Invoke();
        return keep && !Busy ? SaveAsync(_chat) : Task.CompletedTask; // an answer saves it when it ends
    }

    /// <summary>A new chat is a sign that somebody will ask something. But once there has been a chat, its model is loaded, and the engine still knows that chat: whoever goes back to it should not wait.</summary>
    void WarmUpFirst() { if (_engineHas is null) _ = WarmUpAsync(); }

    /// <summary>A new chat with several.</summary>
    public void Begin(ChatGroup group) => Show(new(group: group));

    /// <summary>Others come in or leave, or it is about something else now.</summary>
    public Task ChangeAsync(ChatGroup group)
    {
        _chat.Group = group;
        _chat.Turns.RemoveAll(id => !group.Members.Contains(id));
        Changed?.Invoke();
        return Messages.Count == 0 ? Task.CompletedTask : SaveAsync(_chat, false);
    }

    public void Open(SavedChat chat)
    {
        if (chat.Id != Id) Show(_answering.Find(c => c.Id == chat.Id) ?? new(chat));
    }

    void Show(OpenChat chat)
    {
        Stop(); // an answer still ending keeps its own chat, and saves it
        _reading?.Cancel();
        (_chat, _think, _researches, _skill, Error, _noAnswer, Writing, Writer, Thinking, ThoughtFor, Activity, Steps) = (chat, null, false, null, null, null, null, null, null, null, null, []);
        shelf.Keep(_answering.Append(chat).SelectMany(FilesOf));
        pictures.Keep(_answering.Append(chat).Select(c => c.Id));
        Unseen = [];
        Lost = [];
        TooLong = null;
        brain.Prefer(With?.Model);
        NoteWhileIdle();
        Changed?.Invoke();
    }

    /// <summary>Chats from elsewhere. Each stands in the list where its time puts it.</summary>
    /// <param name="progress">How many are saved.</param>
    public async Task TakeAsync(IReadOnlyList<SavedChat> chats, Action<int> progress)
    {
        var taken = new List<SavedChat>();
        try
        {
            foreach (var one in chats)
            {
                await store.SaveAsync(one);
                taken.Add(one);
                if (taken.Count % 20 == 0) progress(taken.Count);
            }
        }
        finally
        {
            var ids = taken.Select(c => c.Id).ToHashSet();
            Saved = [.. Saved.Where(c => !ids.Contains(c.Id)).Concat(taken).OrderByDescending(c => c.Updated)];
            _deleted.ExceptWith(ids); // the user wants it back
            if (ids.Contains(Id) && !Busy) Show(new(taken.Find(c => c.Id == Id)));
            Changed?.Invoke();
        }
    }

    public async Task DeleteAsync(SavedChat chat)
    {
        _deleted.Add(chat.Id); // an answer being written would save it again
        if (chat.Id == Id) New();
        Saved.RemoveAll(c => c.Id == chat.Id);
        Changed?.Invoke();
        foreach (var file in chat.Files ?? []) await shelf.DeleteAsync(file); // first: without the chat nobody would find them any more
        await pictures.DeleteAsync(chat.Id, chat.Pictures);
        await store.DeleteAsync(chat.Id);
        try { await brain.ForgetAsync(chat.Id); }
        catch (Exception ex) { Console.WriteLine($"[brainspawn] what was kept of a chat is still there: {ex.Message}"); } // until the app is quit
        try { await coaching.ForgetChatAsync(chat.Id); }
        catch (Exception ex) { Error = "The chat was deleted, but the answers you marked in it weren't: " + ex.Message; Changed?.Invoke(); }
    }

    /// <summary>From now on, questions are looked up in this file, too.</summary>
    /// <param name="chat">The <see cref="Id"/> of the chat that was open when the user added it. Reading a long one takes a while.</param>
    public async Task AddAsync(TextFile file, string chat)
    {
        var added = await shelf.AddAsync(file);
        if (chat != Id) { await shelf.DeleteAsync(added); return; }
        _chat.Files.Add(added);
        Changed?.Invoke();
        _ = passages.PrepareAsync((await shelf.OpenAsync([added]))[0].Text);
        if (Messages.Count > 0 && !Busy) await SaveAsync(_chat, false);
    }

    /// <summary>Why no picture can be shown in this chat, whatever the model. Null: it can.</summary>
    public string? NoPictures => With is { On: not null, TakesPictures: false } who ? $"{who.Name} can't be shown pictures yet. That needs a newer version of BrainSpawn on {who.Place}." : null;

    /// <summary>The next question shows this picture.</summary>
    /// <param name="chat">As with <see cref="AddAsync"/>.</param>
    public void AddPicture(string name, (byte[] File, string Type, int Width, int Height) read, string chat)
    {
        if (NoPictures is { } why) throw new IOException(why);
        if (chat != Id) return;
        var picture = pictures.Add(chat, name, read.File, read.Type, read.Width, read.Height);
        if (_chat.Attached.All(p => p.Id != picture.Id)) _chat.Attached.Add(picture);
        Changed?.Invoke();
        _ = WarmUpAsync(); // to look at it takes a small chip a minute
    }

    public void RemovePicture(ChatPicture picture)
    {
        _chat.Attached.Remove(picture);
        _reading?.Cancel();
        Changed?.Invoke();
    }

    /// <summary>Whether the next answer needs a model that sees.</summary>
    /// <param name="next">A question will be sent before it, with what is attached. Otherwise only what was shown counts.</param>
    public bool ShowsPictures(bool next) => NoPictures is null && (next && _chat.Attached.Count > 0 || Messages.Any(m => m.Message.Pictures is { Count: > 0 }));

    /// <summary>Takes a file out again. What a question has brought from it stays with that question.</summary>
    public async Task RemoveAsync(AddedFile file)
    {
        _chat.Files.Remove(file);
        Changed?.Invoke();
        if (Messages.Count > 0 && !Busy) await SaveAsync(_chat, false);
        try { await shelf.DeleteAsync(file); }
        catch (Exception ex) { Error = $"{file.Name} couldn't be deleted from this device: {ex.Message}"; Changed?.Invoke(); }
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
        List<ChatPicture>? shows = _chat.Attached.Count > 0 ? [.. _chat.Attached] : null;
        _chat.Attached.Clear();
        var asked = new WaitingQuestion(text.Trim(), shows, TakeResearch(), TakeSkill());
        if (!Busy) return AskAsync(asked, _chat.Tree.Last);
        if (_stop!.IsCancellationRequested) _chat.Waiting.Insert(_chat.Now++, asked); // that answer takes a moment to end, and may be another chat's
        else _chat.Waiting.Add(asked);
        Changed?.Invoke();
        return Task.CompletedTask;
    }

    /// <summary>Asks the first of those that wait.</summary>
    public Task NextAsync()
    {
        if (Busy || _chat.Waiting.Count == 0) return Task.CompletedTask;
        _chat.Now = 0;
        var next = _chat.Waiting[0];
        _chat.Waiting.RemoveAt(0);
        return AskAsync(next, _chat.Tree.Last);
    }

    public Task ForgetAsync(int waiting)
    {
        _chat.Waiting.RemoveAt(waiting);
        if (waiting < _chat.Now) _chat.Now--;
        Changed?.Invoke();
        return Busy ? Task.CompletedTask : SaveAsync(_chat, false); // an answer saves it when it ends
    }

    /// <summary>Asks something else in the place of a question, about the same pictures and with the same skill. The first one stays, with what followed it.</summary>
    public Task EditAsync(int index, string text) => Busy || string.IsNullOrWhiteSpace(text) ? Task.CompletedTask : AskAsync(new(text, _chat.Tree.All[index].Pictures, _chat.Tree.All[index].Research == true, _chat.Tree.All[index].Skill is { Found: not true } chosen ? chosen : null), _chat.Tree.Before(index));

    /// <summary>Asks the same again without the skill that it got. The first one stays, with what followed it.</summary>
    public Task AskPlainlyAsync(int index) => Busy ? Task.CompletedTask : AskAsync(new(_chat.Tree.All[index].Text, _chat.Tree.All[index].Pictures, _chat.Tree.All[index].Research == true), _chat.Tree.Before(index), plainly: true);

    /// <summary>Shows another version of a message, and what followed that one.</summary>
    public Task TurnToAsync(int version)
    {
        if (Busy) return Task.CompletedTask;
        _chat.Tree.Show(version);
        (Error, _noAnswer) = (null, null);
        Changed?.Invoke();
        return SaveAsync(_chat, false);
    }

    /// <summary>Puts the user's own words in the place of an answer. The first one stays beside it, with what followed it.</summary>
    public Task WriteAsync(ShownMessage answer, string text)
    {
        if (Busy || string.IsNullOrWhiteSpace(text) || answer.Message.Told is not { } told) return Task.CompletedTask;
        _chat.Tree.Add(new("assistant", text.Trim(), "Written by you", Steps: answer.Message.Steps, Told: told with { Cut = false, ByUser = true }), _chat.Tree.Before(answer.Index));
        (Error, _noAnswer) = (null, null);
        Changed?.Invoke();
        return SaveAsync(_chat, false);
    }

    /// <param name="plainly">No skill is looked for.</param>
    Task AskAsync(WaitingQuestion asked, int after, bool plainly = false)
    {
        var last = LastSpeaker;
        _chat.Tree.Add(new("user", asked.Text.Trim(), Pictures: asked.Pictures, Research: asked.Research ? true : null, Skill: asked.Skill), after);
        Plan(Next(asked.Text, last, asked.Pictures is { Count: > 0 }));
        return AnswerAsync(finds: !plainly && asked.Skill is null);
    }

    string? LastSpeaker => Messages.LastOrDefault(m => m.Message.By is not null)?.Message.By;

    /// <param name="shows">There are pictures. When one of them is to answer, it is one who can see them, if there is any.</param>
    List<Assistant> Next(string? text, string? last, bool shows)
    {
        var (all, order) = (Members, Group?.Order);
        if (order == GroupTalk.OneOfThem && all.Where(m => (!shows || brain.Sees(ModelOf(m))) && !IsGone(m)).ToList() is { Count: > 0 } able && (text is null || GroupTalk.Asked(text, all).Count == all.Count)) all = able;
        return GroupTalk.Next(text, all, order, last, Random.Shared.Next);
    }

    void Plan(IEnumerable<Assistant> speakers)
    {
        _chat.Turns.Clear();
        if (Group is null) return;
        var (all, away) = (speakers.Select(s => s.Id).ToList(), LeftOut.Select(m => m.Id).ToHashSet());
        _chat.Away.IntersectWith(away); // whoever is back is one of them again
        _chat.Turns.AddRange(all.All(away.Contains) ? all : all.Where(id => !away.Contains(id))); // asked alone, it is asked all the same
    }

    /// <summary>In a group: those the others have gone on without, until their device is back.</summary>
    public IReadOnlyList<Assistant> LeftOut => Group is null || _chat.Away.Count == 0 ? [] : [.. Members.Where(m => _chat.Away.Contains(m.Id) && IsGone(m))];

    bool IsGone(Assistant who) => ModelOf(who) is { On: not null } model && !brain.IsHere(model);

    /// <summary>In a group: they talk on without the user, each of them once. Those who were stopped come first.</summary>
    public Task TalkOnAsync()
    {
        if (Busy || Group is null || Messages.Count == 0) return Task.CompletedTask;
        if (Speaker is null) Plan(Next(null, LastSpeaker, false));
        return AnswerAsync();
    }

    /// <summary>Tries again what has just failed. In a group that may be someone else's turn than the last answer's.</summary>
    public Task RetryAsync() => Speaker is { } next && next.Id != Messages[^1].Message.By ? Busy ? Task.CompletedTask : AnswerAsync() : AgainAsync();

    /// <summary>In a group: the one whose answer has just failed is left out this time, and those after it get their turn. Its device may be gone for good.</summary>
    public Task GoOnAsync()
    {
        if (Busy || Speaker is not { } missing) return Task.CompletedTask;
        if (IsGone(missing)) _chat.Away.Add(missing.Id);
        _chat.Turns.RemoveAt(0);
        (Error, _noAnswer) = (null, null);
        if (Speaker is not null) return AnswerAsync();
        Changed?.Invoke();
        return SaveAsync(_chat, false);
    }

    /// <summary>Asks again for the last answer, or for the one that failed. The first answer stays beside the new one.</summary>
    public Task AgainAsync()
    {
        if (Busy || Messages.Count == 0 || Fresh) return Task.CompletedTask; // a greeting is not an answer
        if (Messages[^1] is not { Message.Role: "assistant" } answer)
        {
            if (Speaker is null) Plan(Next(Messages[^1].Message.Text, LastSpeaker, Messages[^1].Message.Pictures is { Count: > 0 }));
            return AnswerAsync();
        }
        var waiting = Speaker?.Id == answer.Message.By ? _chat.Turns.Skip(1).ToList() : []; // it broke off, and the others have not had their turn yet
        Plan(Members.Where(m => m.Id == answer.Message.By) is var same && same.Any() ? same : GroupTalk.Round(Members, answer.Message.By).Take(1));
        _chat.Turns.AddRange(waiting);
        _chat.Tree.EndAt(_chat.Tree.Before(answer.Index));
        return AnswerAsync(answer.Index);
    }

    /// <summary>Lets everyone answer whose turn it is.</summary>
    /// <param name="instead">The answer shown until now. It comes back when there is no new one.</param>
    /// <param name="finds">The question is new, and a skill may fit it.</param>
    async Task AnswerAsync(int? instead = null, bool finds = false)
    {
        using var stop = _stop = new CancellationTokenSource();
        var (chat, complete) = (_chat, true);
        _answering.Add(chat);
        if (!chat.Temporary) Underway.Set(chat.Id);
        chat.Noted.Clear();
        Lost = [];
        TooLong = null;
        if (finds && finder.On)
        {
            var question = chat.Tree.Last;
            Activity = ("Starting", -1);
            Changed?.Invoke();
            if (await finder.FindAsync(chat.Tree.All[question].Text, chat.Group is null ? assistants.Find(chat.Assistant) : null, stop.Token) is { } found) chat.Tree.Note(question, m => m with { Skill = found });
        }
        for (var more = true; more; instead = null)
        {
            complete = await AnswerOnceAsync(chat, stop, instead);
            more = complete && _chat == chat && !stop.IsCancellationRequested && Speaker is not null;
        }
        if (_stop == stop) _stop = null;
        _answering.Remove(chat);
        Underway.Set(_answering.LastOrDefault(c => !c.Temporary)?.Id);
        Changed?.Invoke();
        if ((_chat.Now > 0 || complete && _chat == chat) && await MayGoOnAsync()) await NextAsync();
        NoteWhileIdle();
    }

    /// <summary>What waits goes on by itself only when it downloads nothing that the user has not agreed to. Otherwise it waits for "Go on", and that asks.</summary>
    async Task<bool> MayGoOnAsync()
    {
        if (_chat.Waiting.Count == 0) return false;
        var (text, shows, _, _) = _chat.Waiting[0];
        foreach (var model in ModelsFor(text))
            if (!await brain.AgreedAsync(model) || (shows is not null || ShowsPictures(false)) && brain.LacksEyes(model) && !brain.AgreedToEyes(model)) return false;
        return true;
    }

    /// <summary>One answer. True when there is one, and it was neither stopped nor broken off.</summary>
    async Task<bool> AnswerOnceAsync(OpenChat chat, CancellationTokenSource stop, int? instead)
    {
        var (members, question, text, end) = (MembersOf(chat.Assistant, chat.Group), chat.Tree.Last, new StringBuilder(), "");
        var group = members.Count > 0 ? chat.Group : null;
        while (group is not null && chat.Turns.Count > 0 && members.All(m => m.Id != chat.Turns[0])) chat.Turns.RemoveAt(0); // deleted since
        if (group is not null && chat.Turns.Count == 0) return false;
        var who = group is null ? members.FirstOrDefault() : members.First(m => m.Id == chat.Turns[0]);
        var model = group is null ? brain.Model : brain.Find(who!.Model) ?? brain.Chosen;
        var choices = (who?.Choices ?? settings.Choices) with { Think = group is null ? Think : who!.Choices.Think };
        var (thought, clock, seconds, failed, steps) = (new StringBuilder(), new Stopwatch(), 0, false, new List<ToolStep>());
        double? speed = null;
        var pixels = brain.PixelsFor(model);
        var doing = "Reading";
        var at = model; // with its device, once that is known
        Told? told = null;
        var seen = false; // there is something to read
        using var one = CancellationTokenSource.CreateLinkedTokenSource(stop.Token); // ends this answer, and the others still get their turn
        string Own() => group is null ? (steps is [{ Tool: Research.Name }, ..] ? Research.Cited(text.ToString(), steps[0].Sources?.Count ?? 0) : text.ToString()).Trim() : GroupTalk.Own(text.ToString(), who!, members).Trim();
        (Error, _noAnswer, Writing, Writer, Thinking, ThoughtFor, Activity, Steps) = (null, null, "", null, null, null, ("Starting", -1), []);
        Times.Begin();
        Changed?.Invoke();
        var watching = WatchAsync(model, stop, () => text.Length > 0 || thought.Length > 0, () => doing, one.Token);
        void Show(Action change) { Catch(); if (_stop == stop && _chat == chat) { change(); Changed?.Invoke(); } }

        // What the model writes is shown 20 times a second and not for each word: the page took 4 ms for each, and a fast model writes more than it could show.
        Action? soon = null;
        var (shownAt, waits) = (0L, false);
        void ShowSoon(Action change)
        {
            soon = change;
            if (Stopwatch.GetElapsedTime(shownAt).TotalMilliseconds >= 50) Catch(); // also when many pieces are there at once and nothing else gets a turn
            else if (!waits) _ = LaterAsync();
        }
        async Task LaterAsync() { waits = true; await Task.Delay(50); waits = false; Catch(); }
        void Catch()
        {
            if (soon is not { } change) return;
            (soon, shownAt) = (null, Stopwatch.GetTimestamp());
            if (_stop == stop && _chat == chat) { change(); Changed?.Invoke(); }
        }
        void OnThought(string piece)
        {
            Times.End("first word");
            clock.Start();
            thought.Append(piece);
            ShowSoon(() => (Thinking, Activity) = (thought.ToString(), null));
        }
        void OnText(string piece)
        {
            Times.End("first word");
            if (text.Length == 0 && thought.Length > 0) seconds = Math.Max(1, (int)Math.Round(clock.Elapsed.TotalSeconds));
            text.Append(piece);
            ShowSoon(() =>
            {
                var own = group is null ? text.ToString() : Own();
                seen = seen || Markdown.Shows(own);
                (Writing, ThoughtFor, Activity) = (seen ? own : "", seconds, seen ? null : ("Writing", -1));
            });
            if (group is not null && GroupTalk.SpeaksForOthers(text.ToString(), members)) one.Cancel(); // from here on it writes the others' answers
        }
        void Took(ToolStep step)
        {
            text.Clear();
            seen = false;
            steps.Add(step);
            doing = "Reading";
            Show(() => (Steps, Writing, Activity) = ([.. steps], "", ("Reading", -1)));
        }
        if (instead is null && chat.Tree.All[question].Role == "user") await SaveAsync(chat); // a question is not lost when the app is closed before its answer
        Times.Mark("chat saved");
        _noting?.Cancel();
        await _notes; // the engine does one thing after the other, and an answer comes before notes
        Times.Mark("notes stopped");
        try { await (who?.On is null ? HereAsync() : ThereAsync()); }
        catch (Exception) when (one.IsCancellationRequested) { end = ""; }
        catch (Exception ex)
        {
            var why = await brain.ShortOfRoomAsync(model) ?? ex.Message;
            failed = true;
            if (_chat == chat) Error = why;
        }
        Catch();

        // Of a group, everyone who did not see the pictures is named, and not only who spoke last.
        void Saw(bool all)
        {
            var reader = group is null ? model.Title : who!.Name;
            Show(() => Unseen = [.. Unseen.Where(n => group is not null && n != reader && members.Any(m => m.Name == n)), .. all ? Array.Empty<string>() : [reader]]);
        }

        // An assistant of another device: all of it is done there. What it asks the user comes here.
        async Task ThereAsync()
        {
            var shows = chat.Tree.Shown.Any(m => m.Message.Pictures is { Count: > 0 });
            var sees = SeesWith(who!, model);
            Saw(!shows || sees);
            shows &= sees;
            if (chat.Temporary && who is { On: not null, Forgets: false }) throw new IOException(TakesNotes(who)); // it has joined the group since
            var about = string.Join("\n\n", new[] { projects.Find(chat.Project)?.Told ?? "", (await RememberedAsync(null, chat)).Trim() }.Where(t => t.Length > 0)); // of the project only: its own notes are there
            var theirs = 600 + Gist.Tokens(about); // what it is told of itself there, about. How much was read says it more exactly for the next question
            await FitAsync(() => Task.FromResult(theirs), model.On == who!.On ? brain.ReadsAtOnce(model) : ModelCatalogue.ShortestChat);
            Measure(theirs, model.On == who.On ? brain.ReadsAtOnce(model) : ModelCatalogue.ShortestChat);
            var (gist, since) = chat.Tree.Shown.Select(m => m.Message).ToList().InShort();
            var own = since.SelectMany(m => m.Whole().Select(_ => m.Read is { Count: > 0 } || m.Skill is not null ? m.Text : null)).ToList();
            await AskSeeingAsync([.. since.SelectMany(m => m.Whole(shows))], async told =>
            {
                List<Said> said = [.. told.Select((w, i) => new Said(w.Role, w.Content, own[i], Said.Of(w.Pictures)))];
                // Versions there know no other place for it. What the user wrote goes along as their own words, so that nobody takes notes from the instructions.
                if (about.Length > 0 && said.FindIndex(s => s.Role == "user") is >= 0 and var first) said[first] = said[first] with { Text = $"{about}\n\n{said[first].Text}", Own = said[first].Own ?? said[first].Text };
                await AskThemAsync(said);
                return end;
            });

            Task AskThemAsync(List<Said> said) => brain.AskAssistantAsync(who, new(who.IdThere, chat.Id, said, choices.Thinks(model), model.On == who.On ? model.NameThere : null, [.. AgreedOf(chat, who)], gist, chat.Temporary), line =>
            {
                if (line.Thought is { } thinking) OnThought(thinking);
                if (line.Text is { } piece) OnText(piece);
                if (line.Uses is { } tool) Show(() => Activity = (doing = $"Using {tool} on {who.Place}", -1));
                if (line.Step is { } step) Took(step);
                if (line.Lost is { } lost) Show(() => (Lost, LostBy) = (lost, who.Name));
                if (line.Wish is { } wish) _ = AllowAsync(wish);
                if (line.Reason is { } reason) (end, speed) = (reason, line.Speed);
                if (line.Read is { } read) Weigh([.. since.SelectMany(m => m.Whole(shows)).Prepend(new("system", gist ?? ""))], null, read);
            }, one.Token);

            async Task AllowAsync(ToolWish wish)
            {
                try { await brain.AllowAsync(who, new(wish.Id, await AskUserAsync(chat, new(who, wish.Tool, wish.Arguments), one.Token)), one.Token); }
                catch (Exception ex) { if (!one.IsCancellationRequested) Console.WriteLine($"[hive] {who.Name} was not told: {ex.Message}"); } // when the other device has gone, its answer breaks off, too
            }
        }

        // The model gets a picture's file once and then only its id, because every question holds the whole chat. It forgets them when it is unloaded, and says so.
        async Task<string> AskSeeingAsync(List<AiChatMessage> messages, Func<IReadOnlyList<AiChatMessage>, Task<string>> ask)
        {
            if (messages.All(m => m.Pictures is null)) return await ask(messages);
            var sent = _seen.TryGetValue(model.Name, out var known) ? known : _seen[model.Name] = [];
            if (model.IsAnywhere) sent.Clear(); // another device may answer this time
            var given = new HashSet<string>();
            string end;
            try { end = await ask(await WithFilesAsync()); }
            catch (Exception ex) when (sent.Count > 0 && !one.IsCancellationRequested && ex.Message.Contains("unknown picture", StringComparison.Ordinal))
            {
                sent.Clear();
                end = await ask(await WithFilesAsync());
            }
            sent.UnionWith(given);
            return end;

            async Task<List<AiChatMessage>> WithFilesAsync()
            {
                var (all, with) = (new List<AiChatMessage>(), new HashSet<string>(sent));
                foreach (var m in messages)
                {
                    if (m.Pictures is not { } shown) { all.Add(m); continue; }
                    var files = new List<AiChatPicture>();
                    foreach (var p in shown)
                    {
                        var picture = await pictures.ForModelAsync(chat.Id, chat.Tree.All.SelectMany(t => t.Pictures ?? []).First(t => t.Id == p.Id), pixels);
                        files.Add(with.Add(picture.Id) ? picture : AiChatPicture.FromId(picture.Id));
                        given.Add(picture.Id);
                    }
                    all.Add(new(m.Role, m.Content) { Pictures = files });
                }
                if (with.Count - sent.Count is > 0 and var fresh) doing = fresh == 1 ? "Looking at your picture" : "Looking at your pictures"; // takes much longer than reading
                return all;
            }
        }

        async Task HereAsync()
        {
            LookAtSettings();
            var shown = chat.Tree.Shown.Any(m => m.Message.Pictures is { Count: > 0 });
            var shows = shown;
            if (shows && brain.LacksEyes(model) && brain.AgreedToEyes(model) || model is { On: null, Eyes: not null } && brain.StateOf(model) is not { Complete: true })
            {
                doing = "Starting the download";
                await brain.BringAsync(model, one.Token); // with the part that sees, which a question alone would not bring
                doing = "Reading";
            }
            shows &= brain.Sees(model);
            Saw(!shown || shows);
            // The engine has nothing of this chat yet, so going through the others with this assistant first costs only its own time. What was said there is known here then.
            if (Learns(who, chat) && _engineHas != chat) await NoteAsync(model, chat, who, one.Token);
            _engineHas = chat;
            var (given, tables) = await GivenAsync(who, model, chat);
            Times.Mark("tools");
            if (who?.Tools is { Count: > 0 } names && model.KnowsTools)
                Show(() => { if (names.Where(n => given.All(t => t.Name != n)).Select(OwnTools.TitleOf).ToList() is { Count: > 0 } lost) (Lost, LostBy) = (lost, who.Name); });
            var wish = chat.Tree.Shown.LastOrDefault(m => m.Message.Role == "user")?.Message.Text;
            var box = TableTool.With(AskUser.With(CodeTool.With(toolBox, programs, tables, shelf.Pause), wish, (question, stop) => AskChoiceAsync(chat, question, stop)), tables, wish, shelf.Pause, given.Any(t => t.Name == CodeTool.Name));
            var found = chat.Tree.Shown.LastOrDefault(m => m.Message.Role == "user")?.Message is { Research: true } wanted && CanResearch ? await ResearchAsync(wanted.Text) : null;
            List<AiChatMessage> notes = found is null ? [] : [.. Tools.Told(found)];
            async Task<string> FirstAsync() => Beginning(who, chat, await RememberedAsync(who, chat) + (group is null ? "" : "\n\n" + LoreOf(who, chat)), given);
            var (first, lore, gist, files, heard) = ("", "", (string?)null, "", new List<GroupLine>());
            await PrepareAsync();
            if (group is null && who is { Coached: true }) told = new(chat.Project is null ? first : Memories.Without(first, (await book.KnownAsync(who)).Select(e => e.Text).ToHashSet()), given.Count > 0 ? [.. given.Select(t => t.Name)] : null, choices.Thinks(model), model.Name);
            Times.Mark("length");
            var options = choices.For(model);
            if (group is not null) options.Stops = GroupTalk.Ends(members);
            var whole = model is { On: null, IsAnywhere: false }; // it may turn out that there is no room for a chat that long. Then it is shortened here, where its sense is kept, and not by the engine, which leaves out the beginning
            var again = false;
            while (true)
            {
                var messages = group is null ? Character.WithLore(chat.Tree.Shown.Select(m => m.Message).After(first, shows), lore) : GroupTalk.Told(who!, first, members, group.About, heard, gist, files, shows);
                messages.AddRange(notes);
                try
                {
                    end = await Turn.RunAsync(messages, given,
                        (offered, onCall) => AskSeeingAsync(messages, told => brain.AskAsync(model, told, options, choices.Thinks(model) || model.ProviderId is not null ? OnThought : null, OnText, u => { speed = u.GeneratedTokens >= DeviceWork.Enough ? u.DecodeTokensPerSecond : null; Weigh(messages, offered, u.PromptTokens); }, one.Token, offered, onCall, place => { at = place; Show(() => Writer = place.Title); }, whole && steps.Count == 0, choices.Thinks(model), group is null && !chat.Temporary ? chat.Id : null)),
                        async call =>
                        {
                            var step = await Turn.UseAsync(box, who, given, who is null ? new HashSet<string>() : AgreedOf(chat, who), call, text.ToString().Trim(), tool => AskUserAsync(chat, new(who!, tool, call.ArgumentsJson), one.Token),
                                tool => Show(() => Activity = (doing = $"Using {tool.FullTitle}", -1)), one.Token);
                            Took(step);
                            return step;
                        });
                }
                catch (ChatTooLongException ex) when (whole && !one.IsCancellationRequested)
                {
                    whole = false; // what is still too long then is one long message, and of that the engine reads the end
                    Console.WriteLine($"[chat] {model.Name} has no room for {ex.Tokens} tokens: {ex.Message}");
                    Weigh(messages, [.. given.Select(Tools.Definition)], ex.Tokens);
                    await brain.OnDeviceAsync(); // it knows now how long a chat can get
                    await PrepareAsync();
                    continue;
                }
                if (again || group is null || steps.Count > 0 || one.IsCancellationRequested || GroupTalk.Repeated(Own(), who!, heard) is not { } same) break; // what a tool has done is not done twice
                heard.RemoveAt(heard.LastIndexOf(same));
                text.Clear();
                thought.Clear();
                clock.Reset();
                seconds = 0;
                Show(() => (Writing, Thinking, ThoughtFor, Activity) = ("", null, null, ("Finding related words", -1)));
                again = true;
            }

            // Null: the user does not want it after all, and gets an answer without.
            async Task<ToolStep?> ResearchAsync(string question)
            {
                var web = await toolBox.ListAsync([WebSearch.Name, Wikipedia.Name, WebPage.Name]);
                var search = web.FirstOrDefault(t => t.Name == WebSearch.Name) ?? Wikipedia.Info;
                var reader = search.Name == WebSearch.Name ? web.FirstOrDefault(t => t.Name == WebPage.Name) : null;
                var about = $"{(search.Name == WebSearch.Name ? "A few searches made from your question go to your search service" : "A few searches made from your question go to wikipedia.org")}{(reader is null ? "" : $", and up to {Research.MostPages} websites are opened")}. This can take minutes.{(reader is not null && pages.Through is { } device ? $" {device} opens them for this device." : "")}";
                if (!await AskUserAsync(chat, new(null, new(Research.Name, "Research", about, "{}"), question), one.Token)) return null;
                var step = await Research.RunAsync(question, [.. chat.Tree.Shown.Where(m => m.Message.Role == "user").SkipLast(1).Select(m => m.Message.Text)], toolBox, search.Name, reader is not null, async (messages, most, over) =>
                {
                    var said = new StringBuilder();
                    await brain.AskAsync(model, messages, new() { MaxOutputTokens = most, Strategy = "greedy", Temperature = 0 }, null, piece => said.Append(piece), _ => { }, over);
                    return said.ToString();
                }, line => Show(() => Activity = (doing = line, -1)), one.Token);
                Took(step);
                return step;
            }

            async Task PrepareAsync()
            {
                var reads = brain.ReadsAtOnce(model);
                lore = group is null ? LoreOf(who, chat) : "";
                await FitAsync(async () => Gist.Tokens(first = await FirstAsync()) + Gist.Tokens(lore) + given.Sum(t => Gist.Tokens(Tools.Definition(t))) + notes.Sum(m => Gist.Tokens(m.Content)), reads); // once more after shortening: what was noted from this chat is not in it any more then
                chat.First = Gist.Tokens(first) + Gist.Tokens(lore) + given.Sum(t => Gist.Tokens(Tools.Definition(t)));
                Measure(chat.First + notes.Sum(m => Gist.Tokens(m.Content)), reads);
                gist = chat.Tree.Shown.Select(m => m.Message).ToList().InShort().Gist;
                heard = Lines(chat, members);
                files = string.Join("\n\n", chat.Tree.Shown.Select(m => m.Message).ToList().InShort().Since.Where(m => m.Read is { Count: > 0 }).Select(m => m.FromFiles()).Append(chat.Tree.Shown.LastOrDefault(m => m.Message.Role == "user")?.Message.Skill?.Told ?? "").Where(t => t.Length > 0));
            }
        }
        int TokensOf(List<AiChatMessage> read) => read.SelectMany(m => m.Pictures ?? []).Sum(p => chat.Tree.All.SelectMany(t => t.Pictures ?? []).FirstOrDefault(t => t.Id == p.Id)?.Tokens(pixels) ?? 0);

        void Weigh(List<AiChatMessage> read, IReadOnlyList<string>? tools, int counted)
        {
            if (counted > 0) chat.Weight = Math.Clamp((double)counted / (read.Sum(m => Gist.Tokens(m.Content)) + TokensOf(read) + (tools ?? []).Sum(Gist.Tokens)), .3, 3);
        }

        // Looks the question up in the files, and shortens the chat when it is too long with that. The beginning may have had passages that are missing then, so they are looked up again.
        async Task FitAsync(Func<Task<int>> first, int context)
        {
            var most = Passages.Room(brain.ReadsNow(model)); // a file is no reason to load the model again
            if (chat.Tree.Shown.LastOrDefault(m => m.Message.Role == "user") is { Message.Skill: { } skill } asked)
            {
                var given = skill.In(Passages.Room(context), asked.Message.Text, await skills.TextsAsync(skill, shelf.Pause)); // a skill is: the user has chosen it
                if (given != skill) chat.Tree.Note(asked.Index, m => m with { Skill = given });
                most = Math.Max(most / 2, most - Gist.Tokens(given.Told));
            }
            await LookUpAsync(most);
            if (!await ShortenAsync(await first(), context)) return;
            var (before, since) = chat.Tree.Shown.Select(m => m.Message).ToList().InShort();
            var others = await first() + (before is null ? 0 : Gist.Tokens(Gist.Told(before))) + since.Sum(m => m.Size(pixels) - Gist.Tokens(m.FromFiles()));
            await LookUpAsync(Math.Min(most, (int)((context - Math.Min(choices.For(model).MaxOutputTokens, context / 4)) / chat.Weight) - others));
        }

        void Measure(int first, int context)
        {
            if (chat.Tree.Shown.Select(m => m.Message).LastOrDefault(m => m.Role == "user") is not { } asked || !IsTooLong(asked.Size(pixels) + first, chat, context)) return;
            Show(() => TooLong = TooLongFor(model));
        }

        async Task LookUpAsync(int room)
        {
            var since = chat.Tree.Shown.Skip(chat.Tree.Shown.Count - chat.Tree.Shown.Select(m => m.Message).ToList().InShort().Since.Count).ToList();
            if (since.FindLast(m => m.Message.Role == "user") is not { } asked || FilesOf(chat).Count == 0 && asked.Message.Read is null) return;
            var earlier = since.TakeWhile(m => m != asked).ToList();
            var open = await shelf.OpenAsync(FilesOf(chat));
            List<string> questions = [asked.Message.Text, .. earlier.Where(m => m.Message.Role == "user").TakeLast(2).Select(m => m.Message.Text)];
            var read = FileRead.For(open, questions, room, [.. earlier.SelectMany(m => m.Message.Read ?? [])], await passages.MeantAsync(open, questions, room, stop.Token));
            chat.Tree.Note(asked.Index, m => m with { Read = read.Count > 0 ? read : null });
        }

        // When the chat is too long for this model, it gets the beginning as a few sentences. That is settled with the message up to which it goes, so that the model does not have to read all of it anew
        // for each question.
        async Task<bool> ShortenAsync(int first, int context)
        {
            int CutOf(List<ChatMessage> messages, int before, double weight) => Gist.Cut(messages.ConvertAll(m => (int)(m.Size(pixels) * weight)), (int)((first + before) * weight), context,
                choices.For(model).MaxOutputTokens, i => group is not null || messages[i].Role == "user");
            var shown = chat.Tree.Shown;
            var (before, since) = shown.Select(m => m.Message).ToList().InShort();
            if (before is not null && group is null && CutOf([.. shown.Select(m => m.Message)], 0, chat.Weight * 2) == 0) // a model that reads much more has taken over: it gets every word again
            {
                foreach (var old in shown.Where(m => m.Message.Gist is not null)) chat.Tree.Note(old.Index, m => m with { Gist = null });
                await SaveAsync(chat, false);
                return true;
            }
            var cut = CutOf(since, before is null ? 0 : Gist.Tokens(Gist.Told(before)), chat.Weight);
            if (cut == 0) return false;
            var said = shown.Take(shown.Count - since.Count + cut).Select(m => m.Message).ToList(); // all of it again, and not only what is new
            var gist = Gist.Of(said.ConvertAll(m => new GistLine(m.Role == "user" ? "User" : m.Name ?? "Assistant", m.Role == "user", m.Text)), context);
            chat.Tree.Note(shown[said.Count - 1].Index, m => m with { Gist = gist });
            await SaveAsync(chat, false);
            return true;
        }

        if (stop.IsCancellationRequested) end = "stopped";
        one.Cancel(); // ends the watching too
        await watching;
        var mine = _chat == chat; // the user may have opened another chat meanwhile
        var (answer, title) = (Own(), group is null ? at.Title : $"{who!.Name} ({at.Title})");
        if (answer.Length == 0 && end == "stop" && !failed && steps.Exists(s => s.Made is not null)) answer = "Here is the picture."; // it has drawn and says nothing: the picture is the answer
        if (answer.Length > 0) chat.Tree.Add(new("assistant", answer, Note(at, speed, end), thought.Length > 0 ? thought.ToString() : null, seconds, Steps: steps.Count > 0 ? steps : null,
            By: group is null ? null : who!.Id, Name: group is null ? null : who!.Name, Told: told is null ? null : told with { Cut = failed || end is "stopped" or "length" }), question);
        else if (instead is { } before) chat.Tree.EndAt(before);
        if (answer.Length > 0 && !failed && group is not null) chat.Turns.RemoveAt(0);
        var complete = answer.Length > 0 && !failed && end != "stopped";
        if (complete && mine) Answered?.Invoke(chat.Tree.Shown[^1].Message);
        if (answer.Length == 0 && mine) _noAnswer = end switch
        {
            "stopped" => "You stopped it before it wrote anything.",
            "length" when thought.Length > 0 => $"{title} reached the length limit while it was still thinking. Try a simpler question, or turn off Think first.",
            "length" => $"{title} reached the length limit before it wrote anything.",
            _ => $"{title} stopped before writing anything. Small models do that sometimes.",
        };
        if (mine) (Writing, Thinking, Activity, Steps) = (null, null, null, []);
        Changed?.Invoke();
        await SaveAsync(chat);
        _model = at;
        return complete;
    }

    /// <summary>The chat as a group hears it. Whoever has another name now is called by that one.</summary>
    static List<GroupLine> Lines(OpenChat chat, IReadOnlyList<Assistant> members) =>
        [.. chat.Tree.Shown.Select(m => m.Message).ToList().InShort().Since.Select(m => m.Role == "user" ? new GroupLine(null, null, m.Text, m.Pictures is { Count: > 0 } shown ? [.. shown.Select(p => p.Id)] : null) : new(m.By ?? "", members.FirstOrDefault(a => a.Id == m.By)?.Name ?? m.Name ?? "Assistant", m.Text))];

    /// <summary>In characters. The engine keeps one text in its memory: after taking notes it reads the open chat again, which nobody notices in a short one.</summary>
    const int Short = 2000;

    CancellationTokenSource? _noting;
    Task _notes = Task.CompletedTask;
    ModelInfo? _model; // in memory, as far as this page knows
    OpenChat? _engineHas;
    readonly Dictionary<string, HashSet<string>> _seen = []; // the pictures each model was given, by their ids. It may have forgotten them since

    /// <summary>While nothing is being asked, notes are taken with the model that is in memory anyway. A question interrupts that.</summary>
    void NoteWhileIdle()
    {
        if (!Busy && _notes.IsCompleted && _model is { } model && NextToRead(model, null, null) is not null) _notes = WorkAsync();
        async Task WorkAsync()
        {
            using var stop = _noting = new CancellationTokenSource();
            Changed?.Invoke();
            await NoteAsync(model, null, null, stop.Token);
            _noting = null;
            Changed?.Invoke();
        }
    }

    /// <summary>What it knows of the user, except from this chat: that is in the chat itself, unless its beginning is left out.</summary>
    /// <summary>What an assistant, or the model alone, is told before a chat.</summary>
    string Beginning(Assistant? who, OpenChat chat, string remembered, List<ToolInfo> given) => string.Join("\n\n", new[] { who?.Told(settings.Me) ?? settings.Choices.Instructions, projects.Find(chat.Project)?.Told ?? "" }.Where(t => t.Length > 0)) + remembered + (Tools.RuleFor(given) is { Length: > 0 } rule ? "\n\n" + rule : "");

    /// <summary>The tools for an answer, and the tables one of them works with.</summary>
    async Task<(List<ToolInfo> Given, List<Table> Tables)> GivenAsync(Assistant? who, ModelInfo model, OpenChat chat)
    {
        List<ToolInfo> given = [];
        if (who?.Tools is { Count: > 0 } names && model.KnowsTools) given = [.. (await toolBox.ListAsync(names)).Where(t => names.Contains(t.Name))]; // the first time, their servers are started or asked now
        List<Table> tables = model.KnowsTools ? [.. await shelf.TablesAsync(FilesOf(chat))] : [];
        given = [.. given.Select(t => t.Name == CodeTool.Name ? CodeTool.For(t, tables) : t)];
        if (TableTool.For(tables, given.Any(t => t.Name == CodeTool.Name)) is { } whole) given.Add(whole); // it comes with the file, also without an assistant
        return (given, tables);
    }

    (OpenChat Chat, string Model, bool Think)? _warmed;
    (OpenChat Chat, string Model, bool Done)? _ready;

    /// <summary>Whether the chosen model has been made ready before the first question: false while it is being loaded, null when there is nothing to say. A large one takes a minute or two, and whoever waits wants to know.</summary>
    public bool? Ready => _ready is { } r && r.Chat == _chat && r.Model == brain.Model.Name && !Busy && (_chat.Tree.All.Count == 0 || _engineHas is null) ? r.Done : null;

    async void TellIfItTakesLongAsync((OpenChat, string, bool) wish, Task over)
    {
        await Task.WhenAny(over, Task.Delay(1000)); // one that is in memory already is ready at once
        if (over.IsCompleted || _warmed != wish) return;
        _ready = (wish.Item1, wish.Item2, false);
        Changed?.Invoke();
        await over;
        if (_ready?.Chat == wish.Item1 && _ready?.Model == wish.Item2) _ready = over is Task<bool> { Result: true } ? (wish.Item1, wish.Item2, true) : null;
        Changed?.Invoke();
    }

    /// <summary>Whether a model is loaded before the first question is sent. Only a measurement turns it off.</summary>
    public bool WarmsUp { get; set; } = true;

    /// <summary>The user is about to write, or has chosen a model: it is loaded meanwhile. In a chat with messages only while nothing has been asked, because after that the engine knows a chat and would forget it. Whoever only opens the page has nothing loaded. It is only a help, so when it fails, the question will say what is wrong.</summary>
    public async Task WarmUpAsync()
    {
        LookAtSettings();
        await LoadAheadAsync();
        await ReadAheadAsync();
    }

    (string Model, ModelChoice Choice, int Restarts)? _settingsOf;

    /// <summary>With other settings, the engine loads the model again and knows no chat then, so it can be made ready once more.</summary>
    void LookAtSettings()
    {
        var now = (brain.Model.Name, brain.StateOf(brain.Model)?.Choice ?? ModelChoice.Automatic, brain.Restarts);
        if (!Busy && _settingsOf is { } before && before.Model == now.Name && (before.Choice != now.Item2 || before.Restarts != now.Restarts)) (_warmed, _ready, _read, _engineHas) = (null, null, null, null);
        _settingsOf = now;
    }

    CancellationTokenSource? _reading;
    (OpenChat Chat, string Model, bool Think, int Last, string Pictures)? _read;
    Task _loading = Task.CompletedTask;

    /// <summary>The model reads an old chat while the user writes, and looks at the pictures that are attached. It is only a help here, too.</summary>
    async Task ReadAheadAsync()
    {
        var (chat, model) = (_chat, brain.Model);
        var (who, shown) = (MembersOf(chat.Assistant, null).FirstOrDefault(), chat.Tree.Shown);
        var pictured = chat.Attached.Count > 0 || shown.Any(m => m.Message.Pictures is { Count: > 0 });
        if (!WarmsUp || Busy || Noting || chat.Group is not null || who?.On is not null || chat.Attached.Count == 0 && (shown.Count == 0 || _engineHas == chat) || pictured && !brain.Sees(model)) return;
        var choices = (who?.Choices ?? settings.Choices) with { Think = Think };
        var wish = (chat, model.Name, choices.Thinks(model), chat.Tree.Last, string.Join(' ', chat.Attached.Select(p => p.Id)));
        if (_read == wish) return;
        _read = wish;
        _reading?.Cancel();
        var stop = _reading = new CancellationTokenSource();
        try
        {
            // The beginning has to be the one the question will have: with all of its notes, and with those that are still to be made from other chats.
            if (Learns(who, chat) && NextToRead(model, chat, who) is not null || !Memories.AllFit(await NotesAsync(who, chat))) return;
            await _loading;
            var (given, _) = await GivenAsync(who, model, chat);
            if (stop.IsCancellationRequested || Busy || chat != _chat || model != brain.Model) { Again(); return; }
            var messages = shown.Select(m => m.Message).After(Beginning(who, chat, await RememberedAsync(who, chat), given), pictured);
            if (chat.Attached.Count > 0) messages.Add(new("user", "") { Pictures = [.. chat.Attached.Select(p => AiChatPicture.FromId(p.Id))] });
            var (pixels, looked) = (brain.PixelsFor(model), new HashSet<string>());
            for (var i = 0; i < messages.Count; i++)
            {
                if (messages[i].Pictures is not { } here) continue;
                var files = new List<AiChatPicture>();
                foreach (var p in here)
                {
                    var picture = await pictures.ForModelAsync(chat.Id, chat.Attached.Concat(chat.Tree.All.SelectMany(t => t.Pictures ?? [])).First(t => t.Id == p.Id), pixels);
                    files.Add(looked.Add(picture.Id) ? picture : AiChatPicture.FromId(picture.Id));
                }
                messages[i] = new(messages[i].Role, messages[i].Content) { Pictures = files };
            }
            if (stop.IsCancellationRequested) { Again(); return; }
            var clock = Stopwatch.StartNew();
            if (await brain.ReadAheadAsync(model, messages, choices.For(model), given.Count > 0 ? [.. given.Select(Tools.Definition)] : null, choices.Thinks(model), stop.Token) is not { } read) return;
            if (read.Stopped) { Again(); return; } // something else went first
            if (looked.Count > 0) (_seen.TryGetValue(model.Name, out var known) ? known : _seen[model.Name] = []).UnionWith(looked);
            if (_engineHas is null || !Busy) _engineHas = chat;
            Console.WriteLine($"[chat] {model.Name} has read {read.PromptTokens} tokens ahead{(looked.Count > 0 ? $", with {looked.Count} {(looked.Count == 1 ? "picture" : "pictures")}" : "")}, in {clock.Elapsed.TotalSeconds:0.0} s");
        }
        catch (Exception ex) { if (!stop.IsCancellationRequested && !Busy) Console.WriteLine($"[chat] {model.Name} did not read ahead: {ex.Message}"); } // the question will say what is wrong

        void Again() { if (_read == wish) _read = null; }
    }

    async Task LoadAheadAsync()
    {
        var chat = _chat;
        var said = chat.Tree.All.Count;
        if (!WarmsUp || Busy || Noting || said > 0 && _engineHas is not null || chat.Group is not null || chat.Attached.Count > 0 && brain.LacksEyes(brain.Model)) return; // without what it sees with, it would be loaded twice
        var (who, model) = (MembersOf(chat.Assistant, null).FirstOrDefault(), brain.Model);
        var choices = (who?.Choices ?? settings.Choices) with { Think = Think };
        var wish = (chat, model.Name, choices.Thinks(model));
        if (who?.On is not null || _warmed == wish) return;
        _warmed = wish;
        var over = new TaskCompletionSource<bool>();
        _loading = over.Task;
        try
        {
            await Task.Delay(400); // with the arrow keys, somebody passes several models on the way to theirs
            if (chat != _chat || model != brain.Model) { if (_warmed == wish) _warmed = null; return; }
            var (given, _) = await GivenAsync(who, model, chat);
            if (Busy || chat != _chat) return;
            var system = Beginning(who, chat, "", given).Trim(); // what it remembers depends on the question
            var clock = Stopwatch.StartNew();
            if (await brain.WarmAsync(model, said == 0 && system.Length > 0 ? system : null, said == 0 && given.Count > 0 ? [.. given.Select(Tools.Definition)] : null, choices.Thinks(model), () => TellIfItTakesLongAsync(wish, over.Task)) && over.TrySetResult(true) && chat.Tree.All.Count == said) // else the question came first
                Console.WriteLine($"[chat] {model.Name} was made ready before the question, in {clock.Elapsed.TotalSeconds:0.0} s");
        }
        catch (Exception ex)
        {
            if (Busy || chat != _chat) return; // a question came first, for this model or another: nothing went wrong
            Console.WriteLine($"[chat] {model.Name} was not loaded ahead: {ex.Message}");
        }
        finally { over.TrySetResult(false); }
    }

    async Task<string> RememberedAsync(Assistant? who, OpenChat chat)
    {
        try { return Memories.Told(await NotesAsync(who, chat), chat.Tree.Shown.LastOrDefault(m => m.Message.Role == "user")?.Message.Text ?? "") is { Length: > 0 } told ? "\n\n" + told : ""; }
        catch (Exception ex) { Console.WriteLine($"[memory] {who?.Name ?? "The model"} answers without it: {ex.Message}"); return ""; } // its page says what is wrong
    }

    /// <summary>Whether something is noted from a chat that this one answers in.</summary>
    bool Learns(Assistant? who, OpenChat chat) => who is { Learns: true } || projects.Find(chat.Project) is { Learns: true };

    /// <summary>The notes there are for this chat: of who answers, and of its project. What was noted from the chat itself is told only when its beginning is not in it any more.</summary>
    async Task<List<AiMemoryEntry>> NotesAsync(Assistant? who, OpenChat chat) => [.. Memories.Together(who is null ? [] : await book.KnownAsync(who), projects.Find(chat.Project) is { } project ? await book.ReadAsync(project.Id) : []).Where(e => e.Source != chat.Id || chat.Tree.Shown.Any(m => m.Message.Gist is not null))];

    string LoreOf(Assistant? who, OpenChat chat) => who?.Plays?.ToldOfLore([.. chat.Tree.Shown.Select(m => m.Message.Text)], settings.Me) ?? "";

    /// <summary>The next message to go through for notes. Null when there is none.</summary>
    /// <param name="before">The others with its assistant only, because this one is about to be answered. Null: all, but a long one only after the user has left it.</param>
    /// <param name="by">Who is about to answer it.</param>
    (OpenChat Chat, IReadOnlyList<Assistant> For, Project? Project, int Index)? NextToRead(ModelInfo model, OpenChat? before, Assistant? by)
    {
        foreach (var saved in Enumerable.Reverse(Saved)) // the oldest first
        {
            var project = projects.Find(saved.Project) is { Learns: true } its ? its : null; // it has the notes then, and nobody else
            var learning = project is not null ? [] : MembersOf(saved.Assistant, saved.Group).Where(m => m.Learns).ToList(); // in a group all of them hear it, so one reading is enough
            if (before is not null ? saved.Id == before.Id || (project is not null ? project.Id != before.Project : learning.All(m => m.Id != by?.Id)) : project is null && learning.All(m => m.Model is { } own && own != model.Name)) continue;
            var chat = saved.Id == Id ? _chat : _answering.Find(c => c.Id == saved.Id) ?? new(saved);
            if (before is null && chat == _chat && chat.Tree.Shown.Sum(m => m.Message.Text.Length) > Short) continue;
            for (var i = Math.Max(chat.Read, saved.Read); i < chat.Tree.All.Count; i++) if (chat.Tree.All[i].Role == "user") return (chat, learning, project, i);
        }
        return null;
    }

    /// <summary>Lets the model go through what the user has written. How far it came is saved with each chat, so nothing is lost when the app is closed.</summary>
    async Task NoteAsync(ModelInfo model, OpenChat? before, Assistant? by, CancellationToken stop)
    {
        try
        {
            while (!stop.IsCancellationRequested && NextToRead(model, before, by) is var (chat, learning, project, index))
            {
                var (said, answer) = (chat.Tree.All[index].Text, new StringBuilder());
                if (chat.Tree.Shown.Any(m => m.Index == index)) // what the user has put something else for does not count
                {
                    _engineHas = null;
                    await brain.AskAsync(model, Memories.Ask(said), new() { MaxOutputTokens = 80, Strategy = "greedy", Temperature = 0 }, null, piece => answer.Append(piece), _ => { }, stop);
                    if (stop.IsCancellationRequested) return;
                    if (project is not null && Memories.Read(answer.ToString(), said, await book.ReadAsync(project.Id)) is { Count: > 0 } its) chat.Noted.AddRange(await book.AddAsync(project.Id, its, chat.Id));
                    foreach (var who in learning)
                        if (Memories.Read(answer.ToString(), said, await book.KnownAsync(who)) is { Count: > 0 } notes) chat.Noted.AddRange(await book.AddAsync(MemoryBook.PlaceOf(who), notes, chat.Id));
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
        const string Start = "The user said: ";
        var (text, most) = (shown.Message.Text.ReplaceLineEndings(" "), Memories.LongestNote - Start.Length);
        try { foreach (var place in Project is { } project ? [project.Id] : Members.Select(MemoryBook.PlaceOf).Distinct()) _chat.Noted.AddRange(await book.AddAsync(place, [Start + (text.Length > most ? text[..(most - 3)] + "..." : text)], _chat.Id)); }
        catch (Exception ex) { Error = "Couldn't save the note: " + ex.Message; }
        Changed?.Invoke();
    }

    /// <summary>Takes back a note, from everyone who has taken it.</summary>
    public async Task ForgetAsync(AiMemoryEntry note)
    {
        try
        {
            foreach (var place in Places)
                foreach (var same in book.Of(place).Where(e => _chat.Noted.Contains(e.Id) && e.Text == note.Text).ToList()) await book.ForgetAsync(place, same.Id);
        }
        catch (Exception ex) { Error = "Couldn't undo that: " + ex.Message; }
        Changed?.Invoke();
    }

    static HashSet<string> AgreedOf(OpenChat chat, Assistant who) => chat.Agreed.GetValueOrDefault(who.Id) ?? [];

    async Task<bool> AskUserAsync(OpenChat chat, ToolQuestion question, CancellationToken stop)
    {
        if (chat != _chat) return false; // nobody is there to ask
        Asking = question;
        Changed?.Invoke();
        try
        {
            var yes = await question.Answer.Task.WaitAsync(stop);
            if (yes && question is { ForThisChat: true, Who: { } asker }) (chat.Agreed.TryGetValue(asker.Id, out var agreed) ? agreed : chat.Agreed[asker.Id] = []).Add(Tools.Agreement(question.Tool.Name, question.Arguments));
            return yes;
        }
        finally { Asking = null; }
    }

    static string Note(ModelInfo model, double? speed, string end) => string.Join(" · ", new[]
    {
        model.Title,
        end != "stopped" && speed is { } fast ? $"{fast:0} tokens/s" : null,
        end switch { "stopped" => "stopped", "length" => "ended at the length limit", _ => null },
    }.Where(s => s is not null));

    /// <summary>Until the first text arrives, says what the engine is busy with: the first question to a model downloads and loads it.</summary>
    async Task WatchAsync(ModelInfo model, CancellationTokenSource stop, Func<bool> started, Func<string> doing, CancellationToken over)
    {
        var here = model.On is null && !model.IsAnywhere;
        if (here) _ = library.LookAsync();
        var quiet = Stopwatch.StartNew(); // since the engine last said what it is doing
        var loaded = false;
        while (!over.IsCancellationRequested && !started())
        {
            var progress = await brain.ProgressAsync(model);
            if (progress is null && here && doing() == "Reading" && library.InTheWay is { } other) progress = (other, -1); // a drawing that was stopped ends only after its step

            if (over.IsCancellationRequested || _stop != stop || started()) return;
            if (progress is not null) { quiet.Restart(); loaded = true; }
            // A large model takes its parts from the disk while it reads its first question. Without a sign of life that looks stuck.
            var (now, first) = (doing(), loaded && (doing() == "Reading" || doing().StartsWith("Looking at", StringComparison.Ordinal)));
            Activity = progress ?? (quiet.Elapsed.TotalSeconds < 5 ? now : $"{(first && now == "Reading" ? "Reading your question" : now)}, {quiet.Elapsed.TotalSeconds:0} s so far{(first ? ". The first time takes longer." : "")}", -1);
            Changed?.Invoke();
            try { await Task.Delay(400, over); } catch (OperationCanceledException) { }
        }
    }

    /// <param name="moved">It becomes the newest in the list.</param>
    async Task SaveAsync(OpenChat open, bool moved = true)
    {
        if (open.Temporary || _deleted.Contains(open.Id) || open.Tree.All.All(m => m.Role != "user")) return; // nobody has said anything to the character yet
        var (first, at) = ((open.Tree.Shown.FirstOrDefault(m => m.Message.Role == "user") ?? open.Tree.Shown[0]).Message.Text.ReplaceLineEndings(" "), Saved.FindIndex(c => c.Id == open.Id));
        var chat = new SavedChat(open.Id, at >= 0 && Saved[at] is { From: not null, Title: { } own } ? own : first.Length > 48 ? first[..48].TrimEnd() + "..." : first, moved || at < 0 ? DateTime.UtcNow : Saved[at].Updated, [.. open.Tree.All], open.Tree.Last, [.. open.Waiting.Select(w => w.Text)], open.Assistant, Math.Max(open.Read, at < 0 ? 0 : Saved[at].Read), open.Group, open.Files.Count > 0 ? [.. open.Files] : null, open.Waiting.Exists(w => w.Pictures is not null) ? [.. open.Waiting.Select(w => w.Pictures)] : null, open.Weight, open.First, open.Project, open.Waiting.Exists(w => w.Skill is not null) ? [.. open.Waiting.Select(w => w.Skill)] : null, at < 0 ? null : Saved[at].From);
        if (at >= 0) Saved.RemoveAt(at);
        Saved.Insert(moved || at < 0 ? 0 : at, chat);
        Changed?.Invoke();
        try
        {
            await shelf.SaveAsync(FilesOf(open)); // those of its project, too: what was compared in them
            await pictures.SaveAsync(open.Id, chat.Pictures);
            await store.SaveAsync(chat);
        }
        catch (Exception ex) { Error = "Couldn't save this chat on this device: " + ex.Message; Changed?.Invoke(); }
    }
}

/// <summary>How full a chat is for its model.</summary>
/// <param name="Reads">What the model can read at once, its answer included, in tokens.</param>
/// <param name="Percent">Of the room there is beside an answer. At 100 the beginning is shortened.</param>
/// <param name="Shortened">The model gets the beginning in a few sentences already.</param>
public sealed record ChatFill(ModelInfo Model, int Reads, int Percent, bool Shortened);
