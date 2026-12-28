using System.Collections.Concurrent;
using System.Runtime.Versioning;
using SpawnDev.AI;

namespace BrainSpawn.Brain;

/// <summary>
/// Keeps the answers that the user has marked, and has assistants learn from them. They always learn from all of them, and begin with the model as it was: whoever goes on from the last time forgets
/// what came before it. What is new replaces what an assistant has only if it does better with answers from chats that neither has seen.
/// </summary>
/// <param name="folder">With a folder for each assistant, and a file for each answer.</param>
[UnsupportedOSPlatform("browser")]
public sealed class Coach : IDisposable
{
    readonly IAssistantStore _assistants;
    readonly School _school;
    readonly string _folder;
    readonly Action<string> _log;
    readonly ConcurrentDictionary<string, JsonFiles<Mark>> _files = [];
    readonly SemaphoreSlim _turn = new(1);

    public Coach(IAssistantStore assistants, School school, string folder, Action<string> log)
    {
        (_assistants, _school, _folder, _log) = (assistants, school, Path.GetFullPath(folder), log);
        (school.LearnedFor, school.Gone) = (LearnedAsync, GoneAsync);
    }

    string FolderOf(string assistant) => Assistant.IsId(assistant) ? Path.Combine(_folder, assistant) : throw new ArgumentException("This assistant doesn't exist.");

    JsonFiles<Mark> FilesOf(string assistant) => _files.GetOrAdd(assistant, a => new(FolderOf(a), BrainJson.Default.Mark, m => m.Id, Mark.Checked, _log));

    /// <summary>The oldest first.</summary>
    public async Task<List<Mark>> MarksAsync(string assistant) => [.. (await FilesOf(assistant).ListAsync()).Where(m => m.Assistant == assistant).OrderBy(m => m.Time)];

    /// <summary>Keeps one, in the place of an earlier one of the same answer.</summary>
    /// <exception cref="ArgumentException">Nothing can be learned from it.</exception>
    public Task<Mark> MarkAsync(Mark mark) => InTurnAsync(async () =>
    {
        if (Mark.Checked(mark with { Id = NewId(), Time = DateTimeOffset.Now }) is not { } good) throw new ArgumentException("This answer can't be used for learning.");
        var marks = await MarksAsync(good.Assistant);
        // A whole chat is learned from, or kept aside, and that never changes: what one lesson has learned must not be the test of the next.
        good = good with { Aside = marks.Find(m => m.Chat == good.Chat)?.Aside ?? marks.Count(m => !m.Aside) >= Mark.LeastLearned / Mark.LeastAside * (marks.Count(m => m.Aside) + 1) };
        await FilesOf(good.Assistant).SaveAsync(good);
        foreach (var before in marks.Where(m => m.Chat == good.Chat && m.At == good.At)) await FilesOf(good.Assistant).DeleteAsync(before.Id);
        return good;
    });

    public async Task UnmarkAsync(string assistant, string id) { if (Assistant.IsId(id)) await FilesOf(assistant).DeleteAsync(id); }

    /// <summary>The user has deleted a chat. What was marked in it would be a copy of it.</summary>
    public Task ForgetChatAsync(string chat) => InTurnAsync(async () =>
    {
        foreach (var assistant in Everybody())
            foreach (var mark in (await MarksAsync(assistant)).Where(m => m.Chat == chat)) await FilesOf(assistant).DeleteAsync(mark.Id);
        return true;
    });

    /// <summary>Notes have changed. Those that are gone are taken out of what an assistant was told, too.</summary>
    /// <param name="changed">Whose: an assistant's, or <see cref="Memories.Shared"/>.</param>
    public async Task NotesAsync(string changed, IMemoryStore memories)
    {
        if (changed != Memories.Shared && !Directory.Exists(FolderOf(changed))) return; // nothing is marked
        var shared = await memories.ReadAsync(Memories.Shared); // also for one that shares no more: it was told them then, and they are not forgotten
        foreach (var assistant in changed == Memories.Shared ? [.. Everybody()] : new[] { changed })
            await OnlyAsync(assistant, Memories.Together(await memories.ReadAsync(assistant), shared).Select(e => e.Text).ToHashSet());
    }

    Task OnlyAsync(string assistant, HashSet<string> known) => InTurnAsync(async () =>
    {
        foreach (var mark in await MarksAsync(assistant))
        {
            if (mark.Messages[0] is not { Role: "system" } told || Memories.Without(told.Content, known) is var left && left == told.Content) continue;
            await FilesOf(assistant).SaveAsync(mark with { Id = NewId(), Messages = [new("system", left), .. mark.Messages.Skip(1)], });
            await FilesOf(assistant).DeleteAsync(mark.Id);
        }
        return true;
    });

    /// <summary>The user has deleted an assistant.</summary>
    public Task ForgetAsync(string assistant) => InTurnAsync(async () =>
    {
        var folder = FolderOf(assistant);
        var state = await _school.LookAsync();
        foreach (var lesson in state.UnderWay.Where(u => u.What.For == assistant)) await _school.StopAsync(lesson.What.Id, keep: false);
        foreach (var lesson in state.Learned.Where(l => l.For == assistant)) await _school.DeleteAsync(lesson.Id);
        if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        _files.TryRemove(assistant, out _);
        return true;
    });

    IEnumerable<string> Everybody() => Directory.Exists(_folder) ? Directory.EnumerateDirectories(_folder).Select(f => Path.GetFileName(f)).Where(Assistant.IsId) : [];

    /// <summary>Has an assistant learn from all that is marked.</summary>
    /// <param name="chosen">The model chosen for chats. An assistant without a model of its own answers with it.</param>
    /// <exception cref="ArgumentException">It cannot learn now. The message says why.</exception>
    public async Task StartAsync(string assistant, string? chosen, CancellationToken stop)
    {
        var who = await FindAsync(assistant) ?? throw new ArgumentException("This assistant doesn't exist.");
        var state = await _school.LookAsync();
        if (state.UnderWay.Exists(u => u.What.For == who.Id && u.State.Error is null)) throw new ArgumentException($"{who.Name} is already learning.");
        var marks = await MarksAsync(who.Id);
        var (learn, aside) = (marks.FindAll(m => !m.Aside), marks.FindAll(m => m.Aside));
        if (learn.Count < Mark.LeastLearned || aside.Count < Mark.LeastAside)
            throw new ArgumentException($"You need at least {Mark.LeastLearned} answers for learning and {Mark.LeastAside} from other chats for testing. So far you have {learn.Count} and {aside.Count}.");
        if ((who.Model ?? chosen) is not { } answers) throw new ArgumentException($"Choose a model for {who.Name} first.");
        var (learner, from) = state.LearnerOf(who, answers);
        var before = state.Learned.FindAll(l => l.For == who.Id);
        await _school.StartAsync(new Lesson(NewId(), before.Count(l => l.Name is not null) is > 0 and var n ? $"{who.Name} {n + 1}" : who.Name, learner, DateTimeOffset.Now)
        {
            For = who.Id, Marks = marks.ConvertAll(m => m.Id), Aside = aside.Count, From = from, Instead = who.Model, Rounds = MostRounds, Speed = learn.Count < Many ? 2e-4f : 1e-4f,
            Rival = before.Find(l => l.Name == answers && l.Model == learner && l.KnowsOnly(marks))?.Id,
        }, learn.ConvertAll(m => m.Example()), aside.ConvertAll(m => m.Example()), stop);
    }

    /// <summary>It stops before that when the answers kept aside have not got better for a while.</summary>
    const int MostRounds = 12;

    /// <summary>
    /// From so many answers on it learns at half the speed: a round has more steps then, and it forgets less of what it knew. Measured with one answer in five kept aside, loss with those and time on a
    /// GeForce 940MX. Qwen3 0.6B, 8 answers: 0.061 in 125 s fast, 0.096 in 159 s slow, both with 11 of 12 other questions right. 16 answers: 0.056 in 179 s with 10 right, 0.044 in 249 s with 11.
    /// SmolLM2 360M, 16 answers: 0.080 in 198 s, 0.104 in 259 s, both with 9 right, one more than before.
    /// </summary>
    const int Many = 16;

    /// <summary>Takes from an assistant what it has learned from answers that are deleted now. It answers with what it had before.</summary>
    public async Task ForgetDeletedAsync(string assistant)
    {
        var marks = await MarksAsync(assistant);
        foreach (var lesson in (await _school.LookAsync()).Learned.Where(l => l.For == assistant && !l.KnowsOnly(marks))) await _school.DeleteAsync(lesson.Id);
    }

    /// <summary>A lesson is done. If it was good, the assistant answers with what it has learned from now on.</summary>
    async Task LearnedAsync(Lesson lesson)
    {
        if (await FindAsync(lesson.For!) is not { } who) { await _school.DeleteAsync(lesson.Id); return; }
        foreach (var old in (await _school.LookAsync()).Learned.Where(l => l.For == lesson.For && l.Name is null && l.Id != lesson.Id)) await _school.DeleteAsync(old.Id); // the last one in vain is enough to know of
        if (lesson.Name is { } name && who.Model == lesson.Instead) await _assistants.SaveAsync(who with { Model = name, Updated = DateTime.UtcNow }); // unless the user has chosen another model meanwhile
    }

    /// <summary>What an assistant has learned is deleted. It answers with what it had before.</summary>
    async Task GoneAsync(Lesson lesson)
    {
        if (lesson is not { For: { } id, Name: { } name } || await FindAsync(id) is not { } who || who.Model != name) return;
        var back = lesson.Instead is { } before && _school.Knows(before) is false ? lesson.Model : lesson.Instead;
        await _assistants.SaveAsync(who with { Model = back, Updated = DateTime.UtcNow });
    }

    async Task<Assistant?> FindAsync(string id) => (await _assistants.ListAsync()).Find(a => a.Id == id);

    static string NewId() => Guid.NewGuid().ToString("N");

    async Task<T> InTurnAsync<T>(Func<Task<T>> work)
    {
        await _turn.WaitAsync();
        try { return await work(); }
        finally { _turn.Release(); }
    }

    public void Dispose() => (_school.LearnedFor, _school.Gone) = (null, null);
}
