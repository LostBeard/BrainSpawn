using BrainSpawn.Brain;
using BrainSpawn.Web.Device;
using SpawnDev.AI;
using SpawnDev.AI.Server;
using SpawnDev.ILGPU.ML.Hub;

namespace BrainSpawn.Web.Brain;

/// <summary>Models on WebGPU, in a worker of this page: one for all tabs where the browser allows that, so the page stays responsive.</summary>
public sealed class WorkerEngine(AiWorkerClient worker, HubModelSource source, DeviceFit device) : IEngine
{
    const long SpareRoom = 100_000_000; // for chats, and because a browser clears everything when it runs out

    public async Task<EngineState> LookAsync()
    {
        var fit = await device.LookAsync();
        return new(fit.CanCompute ? null : "This browser cannot use the graphics chip for computing (WebGPU), which the models need. A current Chrome or Edge can, on most devices.", fit.Large);
    }

    public async Task<Dictionary<string, ModelState>> OnDeviceAsync()
    {
        var files = (await source.Store.ListAsync()).ToDictionary(e => e.Key);
        return ModelCatalogue.All.Where(m => files.ContainsKey(KeyOf(m))).ToDictionary(m => m.Name, m => new ModelState(m.Name, files[KeyOf(m)].SizeBytes, files[KeyOf(m)].Complete, Fits: true));
    }

    public async Task<Shortage?> ShortageAsync(ModelInfo model)
    {
        var here = (await source.Store.ListAsync()).FirstOrDefault(e => e.Key == KeyOf(model));
        return here.Complete || await Room.FitsAsync(model.Bytes - here.SizeBytes + Math.Min(model.Bytes, SpareRoom)) ? null : Shortage.Disk;
    }

    public Task<string> AskAsync(ModelInfo model, IReadOnlyList<AiChatMessage> messages, Action<string> onText, Action<AiChatUsage> onUsage, CancellationToken stop) =>
        worker.ChatStreamAsync(model.Name, messages, Sampling.For(model), onText, null, stop, onUsage);

    public Task<AiProgress?> ProgressAsync() => worker.GetProgressAsync();

    public Task DeleteAsync(ModelInfo model) => source.Store.RemoveAsync(KeyOf(model));

    string KeyOf(ModelInfo model) => source.CacheKey(model.Repo, model.File);
}

/// <summary>How freely a model picks its words.</summary>
static class Sampling
{
    public static AiGenerationOptions For(ModelInfo model) => new() { MaxOutputTokens = model.LongestAnswer, Strategy = "top_p", Temperature = 0.7f, TopP = 0.9f, RepetitionPenalty = 1.05f };
}
