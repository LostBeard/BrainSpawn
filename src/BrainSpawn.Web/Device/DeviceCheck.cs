using System.Diagnostics;
using System.Text;
using System.Text.Json;
using BrainSpawn.Web.Services;
using SpawnDev.SpawnJS;
using SpawnDev.SpawnJS.JSObjects;
using SpawnDev.SpawnJS.WebWorkers;

namespace BrainSpawn.Web.Device;

/// <summary>
/// Finds out what this device can do for BrainSpawn by doing it: starts a worker, computes on the GPU, writes a file, connects two WebRTC peers.
/// Every change is saved before the work it announces starts. When a step kills the page (a phone that runs out of memory), the next visit
/// finds that step still marked as running and says so.
/// </summary>
public sealed partial class DeviceCheck
{
    const string Key = "brainspawn.devicecheck";
    const string ConnectionServer = "stun:hub.spawndev.com:3478";
    /// <summary>The step only run on request: it may close the page.</summary>
    public const string GpuMemory = "gpumemory";

    readonly SpawnJSRuntime _js;
    readonly WebWorkerService _workers;
    readonly LocalStore _store;
    CheckRecord _record;
    bool _withServer;

    public DeviceCheck(SpawnJSRuntime js, WebWorkerService workers, LocalStore store)
    {
        (_js, _workers, _store) = (js, workers, store);
        _record = Load() ?? NewRecord();
    }

    public IReadOnlyList<CheckStep> Steps => _record.Steps;
    public bool Running { get; private set; }
    public bool Started => _record.Steps.Any(s => s.Done);
    public CheckStep? Interrupted => _record.Steps.FirstOrDefault(s => s.State == StepState.Interrupted);
    /// <summary>Some ordinary step has not run yet (the check was interrupted).</summary>
    public bool Unfinished => _record.Steps.Any(s => s.State == StepState.Waiting && s.Id != GpuMemory);

    public event Action? Changed;

    public StepState this[string id] => _record.Steps.First(s => s.Id == id).State;

    static CheckRecord NewRecord() => new()
    {
        Build = BuildInfo.Summary,
        StartedUtc = DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm"),
        Steps =
        [
            new() { Id = "browser", Title = "Browser" },
            new() { Id = "worker", Title = "Background worker" },
            new() { Id = "gpu", Title = "Graphics chip (WebGPU)" },
            new() { Id = "compute", Title = "Computing on the graphics chip" },
            new() { Id = "webgl", Title = "Older graphics (WebGL 2)" },
            new() { Id = "storage", Title = "Storage for models" },
            new() { Id = "webrtc", Title = "Device to device connection (WebRTC)" },
            new() { Id = GpuMemory, Title = "Graphics memory limit" },
        ],
    };

    CheckRecord? Load()
    {
        if (_store.Get(Key) is not { } json) return null;
        try
        {
            var record = JsonSerializer.Deserialize(json, CheckJson.Default.CheckRecord);
            var expected = NewRecord().Steps.Select(s => s.Id);
            if (record is null || !record.Steps.Select(s => s.Id).SequenceEqual(expected)) return null; // another version's steps
            foreach (var step in record.Steps.Where(s => s.State == StepState.Running)) step.State = StepState.Interrupted;
            return record;
        }
        catch (JsonException) { return null; }
    }

    void Save()
    {
        _store.Set(Key, JsonSerializer.Serialize(_record, CheckJson.Default.CheckRecord));
        Changed?.Invoke();
    }

    /// <summary>Runs every ordinary step from the start.</summary>
    public Task RunAllAsync()
    {
        if (Running) return Task.CompletedTask;
        _record = NewRecord();
        return RunAsync(s => s.Id != GpuMemory);
    }

    /// <summary>Runs the ordinary steps that have not run, leaving out the one that was interrupted.</summary>
    public Task RunRestAsync() => RunAsync(s => s.State == StepState.Waiting && s.Id != GpuMemory);

    public Task RunGpuMemoryAsync() => RunAsync(s => s.Id == GpuMemory);

    /// <summary>Tries the connection again with SpawnDev's server telling each peer its public address, as a hive does.</summary>
    public async Task RunWithServerAsync()
    {
        if (Running) return;
        _withServer = true;
        try { await RunAsync(s => s.Id == "webrtc"); }
        finally { _withServer = false; }
    }

    async Task RunAsync(Func<CheckStep, bool> which)
    {
        if (Running) return;
        Running = true;
        try
        {
            foreach (var step in _record.Steps.Where(which).ToList())
            {
                step.State = StepState.Running;
                step.Detail = "";
                Save();
                await Task.Delay(50); // the page paints the running step before the work starts
                try
                {
                    (step.State, step.Detail) = await RunStepAsync(step).WaitAsync(TimeSpan.FromMinutes(2));
                }
                catch (TimeoutException) { (step.State, step.Detail) = (StepState.Failed, Join(step.Detail, "No answer within two minutes.")); }
                catch (Exception ex) { (step.State, step.Detail) = (StepState.Failed, Join(step.Detail, ex.Message)); }
                Save();
            }
        }
        finally
        {
            Running = false;
            Changed?.Invoke();
        }
    }

    Task<(StepState, string)> RunStepAsync(CheckStep step) => step.Id switch
    {
        "browser" => Task.FromResult(Browser()),
        "worker" => WorkerAsync(),
        "gpu" => GpuAsync(),
        "compute" => ComputeAsync(),
        "webgl" => Task.FromResult(WebGl()),
        "storage" => StorageAsync(),
        "webrtc" => WebRtcAsync(_withServer),
        GpuMemory => GpuMemoryAsync(step),
        _ => throw new InvalidOperationException(step.Id),
    };

    /// <summary>The whole result as text, for a message or an issue.</summary>
    public string Report()
    {
        var text = new StringBuilder();
        text.AppendLine($"BrainSpawn device check, {_record.StartedUtc} UTC");
        text.AppendLine($"Build {_record.Build}");
        foreach (var step in _record.Steps.Where(s => s.State != StepState.Waiting))
        {
            text.AppendLine();
            text.AppendLine($"[{step.State}] {step.Title}");
            if (step.Detail.Length > 0) text.AppendLine(step.Detail);
        }
        return text.ToString().TrimEnd();
    }

    static string Join(string a, string b) => a.Length == 0 ? b : $"{a}\n{b}";

    static string Size(double bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (1L << 30):0.#} GB",
        >= 1L << 20 => $"{bytes / (1L << 20):0} MB",
        _ => $"{bytes / 1024:0} KB",
    };

    static string Ms(Stopwatch watch) => watch.ElapsedMilliseconds >= 1000 ? $"{watch.Elapsed.TotalSeconds:0.0} s" : $"{watch.ElapsedMilliseconds} ms";
}
