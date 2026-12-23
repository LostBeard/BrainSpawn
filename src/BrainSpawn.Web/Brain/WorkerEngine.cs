using System.Text.Json;
using BrainSpawn.Brain;
using BrainSpawn.Web.Device;
using BrainSpawn.Web.Services;
using SpawnDev.AI;
using SpawnDev.AI.Server;
using SpawnDev.ILGPU.ML.Hub;

namespace BrainSpawn.Web.Brain;

/// <summary>Models on WebGPU, in a worker of this page: one for all tabs where the browser allows that, so the page stays responsive.</summary>
public sealed class WorkerEngine(AiWorkerClient worker, HubModelSource source, DeviceFit device, LocalStore store) : IEngine
{
    const string AddedKey = "brainspawn.models.added";
    const long SpareRoom = 100_000_000; // for chats, and because a browser clears everything when it runs out

    Downloads? _downloads;
    string? _saved;
    List<ModelInfo> _added = [];

    Downloads Downloads => _downloads ??= new(FetchAsync, line => Console.WriteLine("[models] " + line));

    /// <summary>The models the user has added. Always as they are saved, because another tab may have added one.</summary>
    List<ModelInfo> Added
    {
        get
        {
            var saved = store.Get(AddedKey);
            if (saved == _saved) return _added;
            (_saved, _added) = (saved, []);
            try { if (saved is not null) _added = JsonSerializer.Deserialize(saved, BrainJson.Default.ListModelInfo) ?? []; }
            catch (JsonException ex) { Console.WriteLine($"[models] the list of added models could not be read: {ex.Message}"); }
            return _added;
        }
        set => store.Set(AddedKey, JsonSerializer.Serialize(value, BrainJson.Default.ListModelInfo));
    }

    public async Task<EngineState> LookAsync()
    {
        var fit = await device.LookAsync();
        return new(fit.CanCompute ? null : "This browser cannot use the graphics chip for computing (WebGPU), which the models need. A current Chrome or Edge can, on most devices.", fit.Large);
    }

    public async Task<Dictionary<string, ModelState>> OnDeviceAsync()
    {
        var files = (await source.Store.ListAsync()).ToDictionary(e => e.Key);
        var states = new Dictionary<string, ModelState>();
        foreach (var m in ModelCatalogue.All.Concat(Added))
        {
            var (here, download, added) = (files.GetValueOrDefault(KeyOf(m)), Downloads.Of(m.Name), ModelCatalogue.Find(m.Name) is null);
            if (here.SizeBytes > 0 || download is not null || added) states[m.Name] = new(m.Name, here.SizeBytes, here.Complete, Fits: true, Other: added ? m : null, Download: download);
        }
        return states;
    }

    public async Task<Shortage?> ShortageAsync(ModelInfo model)
    {
        var here = (await source.Store.ListAsync()).FirstOrDefault(e => e.Key == KeyOf(model));
        return here.Complete || await Room.FitsAsync(model.Bytes - here.SizeBytes + Math.Min(model.Bytes, SpareRoom)) ? null : Shortage.Disk;
    }

    public async Task<string> AskAsync(ModelInfo model, IReadOnlyList<AiChatMessage> messages, Action<string> onText, Action<AiChatUsage> onUsage, CancellationToken stop)
    {
        await IntroduceAsync(model);
        return await worker.ChatStreamAsync(model.Name, messages, Sampling.For(model), onText, null, stop, onUsage);
    }

    /// <summary>The worker knows our own models from its start. Of the added ones it has to be told, and again after it has been restarted.</summary>
    async Task IntroduceAsync(ModelInfo model)
    {
        if (ModelCatalogue.Find(model.Name) is not null) return;
        await worker.SendAsync("POST", "/ai/models", JsonSerializer.Serialize(new HubModelJson(model.Name, model.Repo, model.File, model.Bytes, model.About), WorkerJson.Default.HubModelJson), Check);
    }

    static void Check(AiWireFrame frame)
    {
        if (frame.T == "error" || frame.Status >= 400) throw new IOException(frame.Data);
    }

    async Task FetchAsync(ModelInfo model, Action<long, long> report, CancellationToken stop)
    {
        await IntroduceAsync(model);
        string? error = null;
        await worker.SendAsync("POST", "/api/pull", JsonSerializer.Serialize(new PullJson(model.Name), WorkerJson.Default.PullJson), frame =>
        {
            Check(frame);
            if (frame.T != "event" || frame.Data is null) return;
            using var json = JsonDocument.Parse(frame.Data);
            if (json.RootElement.TryGetProperty("error", out var wrong)) error = wrong.GetString();
            else if (json.RootElement.TryGetProperty("completed", out var completed)) report(completed.GetInt64(), json.RootElement.TryGetProperty("total", out var total) ? total.GetInt64() : model.Bytes);
        }, stop);
        if (error is not null) throw new IOException(error);
    }

    public Task AddAsync(ModelInfo model)
    {
        Added = [.. Added.Where(m => m.Name != model.Name), model];
        return Task.CompletedTask;
    }

    public Task DownloadAsync(ModelInfo model)
    {
        Downloads.Start(model);
        return Task.CompletedTask;
    }

    public Task StopDownloadAsync(ModelInfo model) => Downloads.StopAsync(model.Name);

    public Task<AiProgress?> ProgressAsync() => worker.GetProgressAsync();

    public async Task DeleteAsync(ModelInfo model)
    {
        await Downloads.StopAsync(model.Name);
        await source.Store.RemoveAsync(KeyOf(model));
        if (Added.Any(m => m.Name == model.Name)) Added = [.. Added.Where(m => m.Name != model.Name)];
    }

    string KeyOf(ModelInfo model) => source.CacheKey(model.Repo, model.File);
}

sealed record HubModelJson(string Name, string Repo, string File, long SizeBytes, string Description);
sealed record PullJson(string Model);

[System.Text.Json.Serialization.JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[System.Text.Json.Serialization.JsonSerializable(typeof(HubModelJson))]
[System.Text.Json.Serialization.JsonSerializable(typeof(PullJson))]
sealed partial class WorkerJson : System.Text.Json.Serialization.JsonSerializerContext;

/// <summary>How freely a model picks its words.</summary>
static class Sampling
{
    public static AiGenerationOptions For(ModelInfo model) => new() { MaxOutputTokens = model.LongestAnswer, Strategy = "top_p", Temperature = 0.7f, TopP = 0.9f, RepetitionPenalty = 1.05f };
}
