using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using BrainSpawn.Brain;
using BrainSpawn.Hive;

namespace BrainSpawn.Server;

/// <summary>
/// Asks the scheduled tasks when their time has come, also while no window is open. One after the other, and only when nobody else wants the models: what the user asks comes first. See Plans/scheduled-tasks.md.
/// </summary>
/// <param name="lender">The models of this computer.</param>
/// <param name="desk">Answers, as it does for the other devices.</param>
public sealed class TaskDesk(TaskFiles files, NativeBrain brain, ILender lender, AssistantDesk desk, TimeProvider clock, Action<string> log) : IAsyncDisposable
{
    /// <summary>Who asks, on the Activity page.</summary>
    public const string Name = "Scheduled";

    /// <summary>For so long nobody must have asked anything.</summary>
    public TimeSpan Quiet { get; init; } = TimeSpan.FromMinutes(1);

    /// <summary>After this it does not wait any longer, and is not interrupted either: some programs ask all day.</summary>
    public TimeSpan Patience { get; init; } = TimeSpan.FromHours(1);

    readonly CancellationTokenSource _over = new();
    readonly SemaphoreSlim _one = new(1);
    readonly Dictionary<string, DateTimeOffset> _waiting = []; // since when a task that is due waits for a quiet moment
    readonly Lock _lock = new();
    CancellationTokenSource? _stop;
    string? _running, _wanted;
    Task _watching = Task.CompletedTask;

    /// <summary>There is a new result.</summary>
    public event Action<ScheduledTask, TaskResult>? Done;

    public TaskFiles Files => files;

    /// <exception cref="ArgumentException">With a sentence for the user.</exception>
    public Task SaveAsync(ScheduledTask task) => files.SaveAsync(task, clock.GetUtcNow());

    /// <summary>Begins to look at the clock.</summary>
    public void Start() => _watching = Task.Run(async () =>
    {
        // Short steps instead of one long wait: the computer may sleep meanwhile, and its clock may be changed.
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15));
        try { do await LookAsync(); while (await timer.WaitForNextTickAsync(_over.Token)); }
        catch (OperationCanceledException) { }
    });

    public async Task<List<TaskState>> StateAsync()
    {
        var (now, results) = (clock.GetUtcNow(), await files.ResultsAsync());
        return [.. (await files.ListAsync()).OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase).Select(t =>
        {
            var its = results.GetValueOrDefault(t.Id) ?? [];
            return new TaskState(t, t.Due(now, clock.LocalTimeZone), Volatile.Read(ref _running) == t.Id, its.Count(r => !r.Read), its.FirstOrDefault());
        })];
    }

    /// <summary>The user wants it now, whatever its time is. That changes nothing about its next one.</summary>
    /// <exception cref="BusyException">Another one is running.</exception>
    public async Task RunNowAsync(string id)
    {
        if ((await files.ListAsync()).Find(t => t.Id == id) is not { } task) throw new ArgumentException("This task is no longer here.");
        lock (_lock)
        {
            if (_running is not null || _wanted is not null) throw new BusyException("Another task is running. Try again when it's done.");
            _wanted = id;
        }
        _ = Task.Run(async () =>
        {
            await _one.WaitAsync();
            try { await RunAsync(task, clock.GetUtcNow(), yields: false, byHand: true); }
            finally { lock (_lock) _wanted = null; _one.Release(); }
        });
    }

    /// <summary>Stops the one that is running. It does not begin again by itself.</summary>
    public void Stop(string id) { lock (_lock) if (_running == id) { _stoppedByUser = true; _stop?.Cancel(); } }
    bool _stoppedByUser;

    /// <summary>Runs what is due, if this is a good moment. Never throws: the next look may go better.</summary>
    public async Task LookAsync()
    {
        if (!await _one.WaitAsync(0)) return; // one is running
        try
        {
            while (!_over.IsCancellationRequested)
            {
                var now = clock.GetUtcNow();
                var due = (await files.ListAsync()).Select(t => (Task: t, At: t.Due(now, clock.LocalTimeZone))).Where(t => t.At <= now).OrderBy(t => t.At).ToList();
                foreach (var id in _waiting.Keys.Where(id => !due.Exists(d => d.Task.Id == id)).ToList()) _waiting.Remove(id);
                foreach (var (task, _) in due) _waiting.TryAdd(task.Id, now);
                if (due.Count == 0) return;
                var (next, at) = due[0];
                var patient = now - _waiting[next.Id] < Patience;
                if (patient && IsBusy(now)) return;
                if (!await RunAsync(next, at!.Value, yields: patient, byHand: false)) return;
            }
        }
        catch (Exception ex) { log($"scheduled tasks: {ex.Message}"); }
        finally { _one.Release(); }
    }

    bool Counts(ServedRequest r) => r.From != Name && r.Route != "/api/pull" && !r.Route.Contains("embed", StringComparison.Ordinal);
    bool IsBusy(DateTimeOffset now) => brain.Activity.Requests.Any(r => Counts(r) && (r.State == "running" || now.UtcDateTime - r.At.AddSeconds(r.Seconds) is var ago && ago >= TimeSpan.Zero && ago < Quiet));

    /// <returns>False: somebody else wanted the models, and it has to begin again later.</returns>
    async Task<bool> RunAsync(ScheduledTask task, DateTimeOffset due, bool yields, bool byHand)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(_over.Token);
        lock (_lock) (_running, _stop, _stoppedByUser) = (task.Id, stop, false);
        // As the clock on the wall shows it: the page shows times as they come.
        due = TimeZoneInfo.ConvertTime(due, clock.LocalTimeZone);
        var (at, time, before) = (clock.GetLocalNow(), Stopwatch.StartNew(), task.Last);
        // Noted before it begins: if this computer breaks down over it, it must not do so again at every start.
        if (!byHand) await files.RanAsync(task.Id, at);
        log($"scheduled tasks: one begins that was due at {due:yyyy-MM-dd HH:mm}"); // not which
        var (gaveWay, watching) = (false, Task.CompletedTask);
        TaskResult result;
        try
        {
            if (yields) watching = Task.Run(async () =>
            {
                while (!stop.IsCancellationRequested)
                {
                    if (brain.Activity.Requests.Any(r => Counts(r) && r.State == "running")) { gaveWay = true; await stop.CancelAsync(); return; }
                    try { await Task.Delay(200, stop.Token); } catch (OperationCanceledException) { return; }
                }
            });
            result = await AskAsync(task, due, at, stop.Token);
        }
        catch (Exception) when (stop.IsCancellationRequested && !_stoppedByUser)
        {
            if (!byHand) await files.RanAsync(task.Id, before); // it is still due: after the user's question, or at the next start of the app
            return false;
        }
        catch (Exception ex) { result = new(NewId(), due, at, 0, task.Ask, null, Error: stop.IsCancellationRequested ? "You stopped it." : ex.Message); }
        finally
        {
            await stop.CancelAsync(); // ends the watching, too
            await watching;
            lock (_lock) (_running, _stop) = (null, null);
            if (gaveWay) log("scheduled tasks: it gives way to somebody who asks, and begins again later");
        }
        result = result with { Seconds = Math.Round(time.Elapsed.TotalSeconds, 1) };
        await files.AddAsync(task.Id, result);
        log($"scheduled tasks: done after {result.Seconds} s{(result.Error is null ? "" : ", without an answer")}");
        Done?.Invoke(task, result);
        return true;
    }

    /// <summary>Nobody is there to be asked. Of web pages only those of a site that the user has named in the task are read: otherwise a page could have the model open an address of its choice.</summary>
    public static bool IsAllowed(ScheduledTask task, string tool, string arguments)
    {
        if (task.Allowed?.Contains(tool) != true) return false;
        if (tool != WebPage.Name) return true;
        return Tools.Agreement(tool, arguments).Split(' ') is [_, { Length: > 1 } site] && Regex.IsMatch(task.Ask, $@"(?<![\w.-]){Regex.Escape(site)}(?![\w-]|\.\w)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    static string NewId() => Guid.NewGuid().ToString("N");

    async Task<TaskResult> AskAsync(ScheduledTask task, DateTimeOffset due, DateTimeOffset at, CancellationToken stop)
    {
        var offer = await lender.OfferAsync();
        if (offer.Models.Count == 0) throw new IOException("There is no model on this computer that could answer.");
        if (task.Model is { } wanted && !offer.Models.Exists(m => m.Name == wanted)) throw new IOException("The model for this task is no longer on this computer. Choose another one.");
        var who = task.Assistant is null ? new Assistant(new('0', 32), "", "", new(), Tools: task.Allowed) : await desk.FindAsync(task.Assistant) ?? throw new IOException("The assistant for this task is no longer on this computer. Choose another one.");
        var (text, steps, refused, end, error) = (new StringBuilder(), new List<ToolStep>(), new List<string>(), (string?)null, (string?)null);
        // Temporary: an assistant would take notes of the same question day after day.
        var question = new AssistantQuestion(who.Id, NewId(), [new("user", task.Ask)], who.Choices.Think, task.Model, [.. (task.Allowed ?? []).Where(t => t != WebPage.Name)], Temporary: true);
        await desk.AnswerAsync(Name, who, question, offer, wish =>
        {
            var yes = IsAllowed(task, wish.Tool.Name, wish.Arguments);
            if (!yes && !refused.Contains(wish.Tool.FullTitle)) refused.Add(wish.Tool.FullTitle);
            return Task.FromResult(yes);
        }, line =>
        {
            if (line.Text is { } piece) text.Append(piece);
            if (line.Step is { } step) { steps.Add(step); text.Clear(); } // what was written before is in the step
            if (line.Reason is { } reason) end = reason;
            if (line.Error is { } wrong) error = wrong;
        }, stop);
        stop.ThrowIfCancellationRequested();
        var answer = text.ToString().Trim();
        var by = task.Assistant is null ? AssistantDesk.ModelFor(who, offer, task.Model).Title : who.Name;
        return new(NewId(), due, at, 0, task.Ask, answer.Length > 0 ? answer : null, by, steps.Count > 0 ? steps : null, refused.Count > 0 ? refused : null, answer.Length > 0 ? null : error ?? "The model wrote nothing.", end == "length");
    }

    public async ValueTask DisposeAsync()
    {
        await _over.CancelAsync();
        await _watching;
        await _one.WaitAsync(); // one that is running ends
        _one.Release();
    }
}
