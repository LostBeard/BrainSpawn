using System.Text.Json;
using BrainSpawn.Brain;
using BrainSpawn.Hive;
using BrainSpawn.Web.Device;
using BrainSpawn.Web.Services;
using SpawnDev.AI;
using SpawnDev.AI.Server;
using SpawnDev.Hive.Membership;
using SpawnDev.SpawnJS;
using SpawnDev.SpawnJS.Cryptography;

namespace BrainSpawn.Web.Brain;

/// <summary>
/// The hive, when this browser is the device in it. A browser lets only a page talk to other devices, not its workers, so one tab does it for all of them, and it is there only while
/// that tab is open. Another tab that needs the hive takes over.
/// </summary>
public sealed class PageHive : IHive
{
    const string RecordKey = "brainspawn.hive", HubKey = "brainspawn.hive.hub"; // the second one is for the tests
    static readonly TimeSpan TakingOver = TimeSpan.FromSeconds(8);

    readonly HiveTabLeadership _tabs;
    readonly HiveHome _home;

    public PageHive(SpawnJSRuntime js, WorkerEngine engine, AiWorkerClient worker, DeviceFit device, LocalStore store, IAssistantStore assistants, MemoryBook book, IToolBox tools)
    {
        static void Log(string line) => Console.WriteLine("[brain] " + line);
        var lender = new PageLender(engine, worker, device);
        var desk = new AssistantDesk(assistants, book, tools, lender, Log);
        _tabs = new("brainspawn-hive", js);
        _home = new(new BrowserWASMCrypto(js), new StoredHive(store), lender, desk, "brainspawn-device", BrowserName.Of(js.Get<string?>("navigator.userAgent") ?? ""), Log, store.Get(HubKey), new PageWire());
        if (!js.IsWindow) return;
        _home.Changed += () => Changed?.Invoke();
        engine.ModelsChanged += _home.OfferChanged;
        lender.ModelsChanged += _home.OfferChanged;
        desk.Changed += _home.OfferChanged;
        _tabs.Releasing += _home.StopAsync;
        _tabs.Changed += () => _ = LookAsync();
        _tabs.Start();
        _ = LookAsync();
    }

    public HiveState State => _home.State is { In: true } now && !_tabs.IsLeader ? now with { Elsewhere = true } : _home.State;

    public Task Known => _home.Known;
    public bool TakesFiles => _home.TakesFiles;
    public event Action? Changed;

    /// <summary>The leading tab goes in. The others only look who belongs to it.</summary>
    async Task LookAsync()
    {
        try { await _home.StartAsync(connect: _tabs.IsLeader); }
        catch (Exception ex) { Console.WriteLine($"[brain] hive: not in it: {ex}"); }
        Changed?.Invoke();
    }

    /// <summary>Makes this the tab that is in the hive.</summary>
    async Task LeadAsync()
    {
        if (!_tabs.IsLeader)
        {
            var mine = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnChanged() { if (_tabs.IsLeader) mine.TrySetResult(); }
            _tabs.Changed += OnChanged;
            try
            {
                _tabs.AskToLead();
                await Task.WhenAny(mine.Task, Task.Delay(TakingOver));
            }
            finally { _tabs.Changed -= OnChanged; }
            if (!_tabs.IsLeader) throw new IOException("The hive is still open in another tab of this browser. Close that tab and try again.");
        }
        await _home.StartAsync();
    }

    async Task LeadingAsync(Func<Task> work)
    {
        await LeadAsync();
        await work();
    }

    public Task ConnectAsync() => LeadAsync();
    public Task BeginAsync(string name) => LeadingAsync(() => _home.BeginAsync(name));
    public Task InviteAsync() => LeadingAsync(_home.InviteAsync);
    public Task AnswerAsync(bool same) => _home.AnswerAsync(same);
    public Task StopInvitingAsync() => _home.StopInvitingAsync();
    public Task JoinAsync(string link, string name) => LeadingAsync(() => _home.JoinAsync(link, name));
    public Task StopJoiningAsync() => _home.StopJoiningAsync();
    public Task LeaveAsync() => LeadingAsync(_home.LeaveAsync);
    public Task RemoveAsync(string id) => LeadingAsync(() => _home.RemoveAsync(id));
    public Task MakeOwnerAsync(string id) => LeadingAsync(() => _home.MakeOwnerAsync(id));
    public Task SettleAsync(string id) => LeadingAsync(() => _home.SettleAsync(id));
    public Task LendAsync(bool lends) => LeadingAsync(() => _home.LendAsync(lends));
    public Task LendAssistantsAsync(bool lends) => LeadingAsync(() => _home.LendAssistantsAsync(lends));
    public Task TakeModelsAsync(bool takes) => LeadingAsync(() => _home.TakeModelsAsync(takes));

    public async Task<string?> ChooseAsync(string model, IReadOnlyCollection<string> without, CancellationToken stop)
    {
        await LeadAsync();
        return await _home.ChooseAsync(model, without, stop);
    }

    public Task AskAsync(string device, string method, string path, string? body, Action<string> onLine, CancellationToken stop) => LeadingAsync(() => _home.AskAsync(device, method, path, body, onLine, stop));

    /// <summary>What has things made by another device.</summary>
    public IMaker MakerOn(string device) => new Elsewhere(this, device);

    sealed class Elsewhere(PageHive hive, string device) : IMaker
    {
        public async Task<Made> MakeAsync(Creation wish, IReadOnlyList<IPiece> sources, Func<IPiece, Task> write, JobReport report, CancellationToken stop)
        {
            await hive.LeadAsync();
            return await hive._home.MakerOn(device).MakeAsync(wish, sources, write, report, stop);
        }
    }

    /// <summary>What this browser needs to be in its hive again. Nothing of it is secret: the key is in the browser's own store and cannot be read.</summary>
    sealed class StoredHive(LocalStore store) : IHiveRecords
    {
        public Task<HiveRecord?> ReadAsync()
        {
            try { return Task.FromResult(store.Get(RecordKey) is { } saved ? JsonSerializer.Deserialize(saved, HiveJson.Default.HiveRecord) : null); }
            catch (JsonException ex) { Console.WriteLine($"[brain] hive: what was saved is damaged: {ex.Message}"); return Task.FromResult<HiveRecord?>(null); }
        }

        public Task WriteAsync(HiveRecord? record)
        {
            if (!store.Set(RecordKey, record is null ? null : JsonSerializer.Serialize(record, HiveJson.Default.HiveRecord))) throw new IOException("This browser doesn't let BrainSpawn save anything, so it can't join a hive. This can happen in a private window.");
            return Task.CompletedTask;
        }
    }
}

/// <summary>What this browser lends to the hive.</summary>
sealed class PageLender(WorkerEngine engine, AiWorkerClient worker, DeviceFit device) : ILender
{
    public async Task<DeviceOffer> OfferAsync()
    {
        if (await engine.LookAsync() is { Missing: not null }) return new(null, true, []);
        var here = await engine.OnDeviceAsync();
        return new(null, true, [.. ModelCatalogue.All.Concat(here.Values.Select(s => s.Other).OfType<ModelInfo>()).Where(m => here.GetValueOrDefault(m.Name) is { Complete: true })
            .Select(m => m with { LongestChat = here[m.Name].Chat is > 0 and var chat ? chat : Math.Min(m.LongestChat, ModelCatalogue.ShortestChat) })],
            Takes: true, Coming: [.. here.Values.Where(s => s.Download is not null).Select(s => (s.Other ?? ModelCatalogue.Known(s.Name)) is { } model ? new ComingModel(model, s.Download!) : null).OfType<ComingModel>()],
            Makes: [.. ModelCatalogue.Makers.Where(m => here.GetValueOrDefault(m.Name) is { Complete: true }).Select(m => m.Name)],
            Seeing: here.Values.Where(s => s is { Complete: true, Sees: true }).Select(s => s.Name).ToList() is { Count: > 0 } seeing ? seeing : null);
    }

    public async Task<DeviceWork> WorkAsync() => engine.Work.Now((await device.LookAsync()).Handheld ? 0.2 : 0.7);

    public async Task TakeAsync(ModelInfo model)
    {
        if (ModelCatalogue.Known(model.Name) is { } ours) model = ours;
        else if (!model.IsFromHub) throw new IOException("This model isn't from Hugging Face.");
        if (await engine.ShortageAsync(model) is not null) throw new IOException($"There isn't enough browser storage on that device: {model.Title} needs {model.Size}.");
        if (ModelCatalogue.Known(model.Name) is null) await engine.AddAsync(model);
        await engine.DownloadAsync(model);
        _ = Room.KeepAsync();
        ModelsChanged?.Invoke();
    }

    public async Task StopTakingAsync(ModelInfo model)
    {
        await engine.StopDownloadAsync(model);
        ModelsChanged?.Invoke();
    }

    public IMaker? Maker { get; } = new PageMaker(engine);

    /// <summary>A download has begun or ended for another device.</summary>
    public event Action? ModelsChanged;

    public async Task ServeAsync(string from, string method, string path, string? body, Action<AiWireFrame> onFrame, CancellationToken stop)
    {
        if (body is null) { await worker.SendAsync(method, path, body, onFrame, stop); return; }
        using var json = JsonDocument.Parse(body);
        var name = json.RootElement.GetProperty("model").GetString()!;
        if ((ModelCatalogue.Find(name) ?? (await engine.OnDeviceAsync()).GetValueOrDefault(name)?.Other) is not { } model) throw new IOException("That model is no longer on the other device.");
        await engine.ServeAsync(model, path, body, onFrame, stop);
    }
}

/// <summary>What the others see of a browser: "Chrome on Android".</summary>
public static class BrowserName
{
    static readonly (string Sign, string Name)[] Browsers = [("OculusBrowser", "Quest Browser"), ("SamsungBrowser", "Samsung Internet"), ("Edg", "Edge"), ("OPR", "Opera"), ("Firefox", "Firefox"), ("FxiOS", "Firefox"), ("CriOS", "Chrome"), ("Chrome", "Chrome"), ("Safari", "Safari")];
    static readonly (string Sign, string Name)[] Systems = [("Quest", "Quest"), ("Android", "Android"), ("iPhone", "iPhone"), ("iPad", "iPad"), ("Windows", "Windows"), ("CrOS", "a Chromebook"), ("Mac OS X", "a Mac"), ("Linux", "Linux")];

    public static string Of(string agent) =>
        $"{Browsers.FirstOrDefault(b => agent.Contains(b.Sign)).Name ?? "Browser"}{(Systems.FirstOrDefault(s => agent.Contains(s.Sign)).Name is { } system ? " on " + system : "")}";
}
