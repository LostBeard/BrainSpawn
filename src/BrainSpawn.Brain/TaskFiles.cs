namespace BrainSpawn.Brain;

/// <summary>What came of a scheduled task.</summary>
/// <param name="Id">32 hexadecimal digits.</param>
/// <param name="Due">When it was planned for.</param>
/// <param name="At">When it began.</param>
/// <param name="Ask">What was asked: the task may have been changed since.</param>
/// <param name="Text">The answer. Null: there is none, see <paramref name="Error"/>.</param>
/// <param name="By">Who answered, for the user: an assistant or a model.</param>
/// <param name="Refused">The titles of the tools that were wanted and not allowed.</param>
/// <param name="Cut">It ended at the length limit.</param>
/// <param name="Read">The user has seen it.</param>
public sealed record TaskResult(string Id, DateTimeOffset Due, DateTimeOffset At, double Seconds, string Ask, string? Text, string? By = null, List<ToolStep>? Steps = null, List<string>? Refused = null, string? Error = null, bool Cut = false, bool Read = false)
{
    [System.Text.Json.Serialization.JsonIgnore] public bool IsLate => At - Due > ScheduledTask.Late;
}

/// <param name="Task">Its id.</param>
/// <param name="All">The newest first.</param>
public sealed record TaskResults(string Task, List<TaskResult> All)
{
    /// <summary>Of each task. Older ones are deleted.</summary>
    public const int Most = 30;

    internal static TaskResults? Checked(TaskResults? read) => read is { All: not null } && Assistant.IsId(read.Task) ? read with { All = [.. read.All.Where(r => r is { Ask: not null } && Assistant.IsId(r.Id) && r.Steps?.Contains(null!) != true && r.Refused?.Contains(null!) != true).Take(Most)] } : null;
}

/// <summary>A task in a backup, with what came of it.</summary>
public sealed record TaskCopy(ScheduledTask Task, List<TaskResult> Results)
{
    public static TaskCopy? Checked(TaskCopy? read) => ScheduledTask.Checked(read?.Task) is { } task && TaskResults.Checked(new(task.Id, read!.Results)) is { } results ? new(task, results.All) : null;

    /// <summary>The user has written the same. Whether it is switched on and when it ran does not matter.</summary>
    public static bool IsSame(ScheduledTask one, ScheduledTask other) => Written(one) == Written(other);

    static string Written(ScheduledTask task) => System.Text.Json.JsonSerializer.Serialize(task with { On = true, Since = default, Last = null }, BrainJson.Default.ScheduledTask);
}

/// <summary>A task as the page shows it.</summary>
/// <param name="Next">When it runs next. In the past: it waits for a quiet moment. Null: not again.</param>
/// <param name="Unread">How many of its results the user has not seen.</param>
public sealed record TaskState(ScheduledTask Task, DateTimeOffset? Next, bool Running, int Unread, TaskResult? Newest = null);

/// <summary>The scheduled tasks and their results in a folder, a JSON file each.</summary>
public sealed class TaskFiles(string folder, Action<string> log)
{
    readonly JsonFiles<ScheduledTask> _tasks = new(folder, BrainJson.Default.ScheduledTask, t => t.Id, ScheduledTask.Checked, log);
    readonly JsonFiles<TaskResults> _results = new(Path.Combine(folder, "results"), BrainJson.Default.TaskResults, r => r.Task, TaskResults.Checked, log);
    readonly SemaphoreSlim _turn = new(1); // the page and the runner both change them

    public Task<List<ScheduledTask>> ListAsync() => _tasks.ListAsync();
    public async Task<List<TaskResult>> ResultsAsync(string task) => (await _results.ListAsync()).Find(r => r.Task == task)?.All ?? [];
    public async Task<Dictionary<string, List<TaskResult>>> ResultsAsync() => (await _results.ListAsync()).ToDictionary(r => r.Task, r => r.All);

    /// <summary>Takes what the user has written. When it ran last is known here only, and what was due before it was changed or switched on does not count.</summary>
    /// <exception cref="ArgumentException">With a sentence for the user.</exception>
    public async Task SaveAsync(ScheduledTask task, DateTimeOffset now)
    {
        if (task.Problem() is { } problem) throw new ArgumentException(problem);
        if (ScheduledTask.Checked(task) is not { } good) throw new ArgumentException("This isn't a scheduled task.");
        await InTurnAsync(async () =>
        {
            var old = (await _tasks.ListAsync()).Find(t => t.Id == good.Id);
            var same = old is not null && old.On == good.On && old.When with { On = null } == good.When with { On = null } && (old.When.On ?? []).SequenceEqual(good.When.On ?? []);
            await _tasks.SaveAsync(good with { Since = same ? old!.Since : now, Last = old?.Last });
        });
    }

    /// <summary>
    /// Takes one from a backup. It is switched off: the file may be somebody else's, and nothing may be asked by itself before the user has looked at it. The results that are here stay.
    /// </summary>
    /// <exception cref="ArgumentException">With a sentence for the user.</exception>
    public async Task RestoreAsync(TaskCopy copy, DateTimeOffset now)
    {
        if (TaskCopy.Checked(copy) is not { } good) throw new ArgumentException("This isn't a scheduled task.");
        await InTurnAsync(async () =>
        {
            var id = good.Task.Id;
            await _tasks.SaveAsync(good.Task with { On = false, Since = now });
            if (good.Results.Count > 0 && await ResultsAsync(id) is { Count: 0 }) await _results.SaveAsync(new(id, good.Results.ConvertAll(r => r with { Read = true })));
        });
    }

    /// <summary>Notes when it ran. Does nothing when it was deleted meanwhile.</summary>
    public Task RanAsync(string id, DateTimeOffset? last) => InTurnAsync(async () =>
    {
        if ((await _tasks.ListAsync()).Find(t => t.Id == id) is { } task) await _tasks.SaveAsync(task with { Last = last });
    });

    public Task AddAsync(string id, TaskResult result) => InTurnAsync(async () =>
    {
        if ((await _tasks.ListAsync()).Exists(t => t.Id == id)) await _results.SaveAsync(new(id, [result, .. (await ResultsAsync(id)).Take(TaskResults.Most - 1)]));
    });

    public Task ReadAsync(string id) => InTurnAsync(async () =>
    {
        if (await ResultsAsync(id) is { } all && all.Exists(r => !r.Read)) await _results.SaveAsync(new(id, all.ConvertAll(r => r with { Read = true })));
    });

    /// <summary>With its results.</summary>
    public Task DeleteAsync(string id) => !Assistant.IsId(id) ? Task.CompletedTask : InTurnAsync(async () =>
    {
        await _tasks.DeleteAsync(id);
        await _results.DeleteAsync(id);
    });

    async Task InTurnAsync(Func<Task> work)
    {
        await _turn.WaitAsync();
        try { await work(); }
        finally { _turn.Release(); }
    }
}
