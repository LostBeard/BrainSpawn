namespace BrainSpawn.Brain;

/// <summary>A download the user has asked for.</summary>
/// <param name="Bytes">What is here so far.</param>
/// <param name="SecondsLeft">At the speed of the last seconds. Null while that is not known.</param>
/// <param name="Waiting">Another one is being downloaded first.</param>
/// <param name="Error">Why it has ended. Started again, it goes on where it stopped.</param>
public sealed record DownloadState(long Bytes, long Total, double? SecondsLeft = null, bool Waiting = false, string? Error = null);

/// <summary>Downloads models one after the other, in the desktop app or in a page. What has ended well is forgotten here: then the model is on the disk.</summary>
/// <param name="fetch">Downloads one, and reports how much is here and how much it will be.</param>
public sealed class Downloads(Func<ModelInfo, Action<long, long>, CancellationToken, Task> fetch, Action<string> log)
{
    sealed class Job(ModelInfo model)
    {
        public ModelInfo Model => model;
        public CancellationTokenSource Stop { get; } = new();
        public DownloadState State { get; set; } = new(0, model.Bytes, Waiting: true);
        public Queue<(long At, long Bytes)> Speed { get; } = [];
        public Task Work { get; set; } = Task.CompletedTask;
    }

    readonly Lock _lock = new();
    readonly SemaphoreSlim _turn = new(1, 1);
    readonly Dictionary<string, Job> _jobs = [];

    /// <summary>Whether one is running or waiting.</summary>
    public bool Busy { get { lock (_lock) return _jobs.Values.Any(j => j.State.Error is null); } }

    public DownloadState? Of(string name) { lock (_lock) return _jobs.GetValueOrDefault(name)?.State; }

    /// <summary>Starts it, or puts it behind the others. One that is running already goes on.</summary>
    public void Start(ModelInfo model)
    {
        Job job;
        lock (_lock)
        {
            if (_jobs.GetValueOrDefault(model.Name)?.State is { Error: null }) return;
            _jobs[model.Name] = job = new(model);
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
            await fetch(job.Model, (bytes, total) => Report(job, bytes, total), job.Stop.Token);
            Forget(job);
        }
        catch (Exception ex) when (ex is OperationCanceledException || job.Stop.IsCancellationRequested) { Forget(job); }
        catch (Exception ex)
        {
            log($"{job.Model.Name} was not downloaded: {ex.Message}");
            job.State = job.State with { SecondsLeft = null, Waiting = false, Error = ex.Message };
        }
        finally { if (turn) _turn.Release(); }
    }

    static void Report(Job job, long bytes, long total)
    {
        var now = Environment.TickCount64;
        job.Speed.Enqueue((now, bytes));
        while (job.Speed.Count > 2 && now - job.Speed.Peek().At > 15_000) job.Speed.Dequeue();
        var (then, before) = job.Speed.Peek();
        job.State = job.State with { Bytes = bytes, Total = total, SecondsLeft = now - then > 2000 && bytes > before ? (total - bytes) * (now - then) / 1000.0 / (bytes - before) : null };
    }

    void Forget(Job job) { lock (_lock) if (_jobs.GetValueOrDefault(job.Model.Name) == job) _jobs.Remove(job.Model.Name); }

    /// <summary>Ends it and forgets its error. What is here stays, and the next start goes on from there.</summary>
    public async Task StopAsync(string name)
    {
        Job? job;
        lock (_lock) job = _jobs.GetValueOrDefault(name);
        if (job is null) return;
        job.Stop.Cancel();
        await job.Work;
        Forget(job);
    }

    public async Task StopAllAsync()
    {
        string[] names;
        lock (_lock) names = [.. _jobs.Keys];
        foreach (var name in names.Reverse()) await StopAsync(name); // the waiting ones first, so that none starts meanwhile
    }
}
