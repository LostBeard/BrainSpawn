namespace BrainSpawn.Brain;

/// <summary>How far something is that takes a while and was asked for: a download, or what a model makes.</summary>
/// <param name="Done">Of <paramref name="Total"/>: bytes of a download, letters of a text that is said.</param>
/// <param name="SecondsLeft">At the speed of the last seconds. Null while that is not known.</param>
/// <param name="Waiting">Another one comes first.</param>
/// <param name="Error">Why it has ended.</param>
/// <param name="Doing">What it does now, for work of several kinds.</param>
/// <param name="Ending">It was stopped, and ends once the step it is at is over.</param>
public sealed record JobState(long Done, long Total, double? SecondsLeft = null, bool Waiting = false, string? Error = null, string? Doing = null, bool Ending = false);

/// <summary>Says how much is done, and of how much.</summary>
public delegate void JobReport(long done, long total, string? doing = null);

/// <summary>Does one after the other, in the desktop app or in a page. What has ended well is forgotten here: then its result is there.</summary>
/// <param name="nameOf">Tells one from the other.</param>
/// <param name="sizeOf">What <see cref="JobState.Total"/> is before the work reports it.</param>
/// <param name="work">Does one, and reports how much is done, and of how much.</param>
/// <param name="patience">How far back the speed is measured, in seconds.</param>
public sealed class JobQueue<T>(Func<T, string> nameOf, Func<T, long> sizeOf, Func<T, JobReport, CancellationToken, Task> work, Action<string> log, int patience = 15)
{
    sealed class Job(T what, string name, long size)
    {
        public T What => what;
        public string Name => name;
        public CancellationTokenSource Stop { get; } = new();
        public JobState State { get; set; } = new(0, size, Waiting: true);
        public Queue<(long At, long Done)> Speed { get; } = [];
        public Task Work { get; set; } = Task.CompletedTask;
    }

    readonly Lock _lock = new();
    readonly SemaphoreSlim _turn = new(1, 1);
    readonly List<Job> _jobs = [];

    Job? Find(string name) => _jobs.Find(j => j.Name == name);

    /// <summary>Whether one is running or waiting.</summary>
    public bool Busy { get { lock (_lock) return _jobs.Exists(j => j.State.Error is null); } }

    /// <summary>In the order they were asked for.</summary>
    public List<(T What, JobState State)> All { get { lock (_lock) return [.. _jobs.Select(j => (j.What, j.State))]; } }

    public JobState? Of(string name) { lock (_lock) return Find(name)?.State; }

    /// <summary>Starts it, or puts it behind the others. One that is running already goes on, and one that has failed is tried again.</summary>
    public void Start(T what)
    {
        Job job;
        lock (_lock)
        {
            var name = nameOf(what);
            if (Find(name) is { } before)
            {
                if (before.State.Error is null) return;
                _jobs.Remove(before);
            }
            _jobs.Add(job = new(what, name, sizeOf(what)));
        }
        job.Work = RunAsync(job);
    }

    async Task RunAsync(Job job)
    {
        var turn = false;
        try
        {
            await _turn.WaitAsync(job.Stop.Token);
            turn = true;
            job.State = job.State with { Waiting = false };
            await work(job.What, (done, total, doing) => Report(job, done, total, doing), job.Stop.Token);
            Forget(job);
        }
        catch (Exception ex) when (ex is OperationCanceledException || job.Stop.IsCancellationRequested) { Forget(job); }
        catch (Exception ex)
        {
            log($"{job.Name} has failed: {ex.Message}");
            job.State = job.State with { SecondsLeft = null, Waiting = false, Error = ex.Message };
        }
        finally { if (turn) _turn.Release(); }
    }

    void Report(Job job, long done, long total, string? doing)
    {
        var now = Environment.TickCount64;
        job.Speed.Enqueue((now, done));
        while (job.Speed.Count > 2 && now - job.Speed.Peek().At > patience * 1000) job.Speed.Dequeue();
        var (then, before) = job.Speed.Peek();
        job.State = job.State with { Ending = job.Stop.IsCancellationRequested, Doing = doing, Done = done, Total = total, SecondsLeft = now - then > 2000 && done > before ? (total - done) * (now - then) / 1000.0 / (done - before) : null };
    }

    void Forget(Job job) { lock (_lock) _jobs.Remove(job); }

    /// <summary>Ends it, or forgets why it has failed.</summary>
    public async Task StopAsync(string name)
    {
        Job? job;
        lock (_lock) job = Find(name);
        if (job is null) return;
        job.State = job.State with { Ending = true };
        job.Stop.Cancel();
        await job.Work;
        Forget(job);
    }

    public async Task StopAllAsync()
    {
        string[] names;
        lock (_lock) names = [.. _jobs.Select(j => j.Name)];
        foreach (var name in names.Reverse()) await StopAsync(name); // the waiting ones first, so that none starts meanwhile
    }
}
