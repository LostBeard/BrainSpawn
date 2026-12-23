using BrainSpawn.Web.Services;
using SpawnDev.AI;
using SpawnDev.AI.Server;
using SpawnDev.ILGPU.ML.Hub;

namespace BrainSpawn.Web.Brain;

/// <summary>
/// The page's way to the models: which one is chosen, which downloads the user agreed to, and asking it. The models run in a worker, one for
/// all tabs where the browser allows that, so the page stays responsive.
/// </summary>
public sealed class BrainClient(AiWorkerClient worker, HubModelSource source, LocalStore store)
{
    const string ModelKey = "brainspawn.model", AgreedKey = "brainspawn.models.agreed";

    public event Action? Changed;

    public ModelInfo Model { get; private set; } = ModelCatalogue.Find(store.Get(ModelKey)) ?? ModelCatalogue.Default;

    public void Choose(ModelInfo model)
    {
        Model = model;
        store.Set(ModelKey, model.Name);
        Changed?.Invoke();
    }

    /// <summary>Nothing is downloaded before the user has agreed to that model's size. This is about the agreement, not about what is on the device:
    /// if the browser clears its storage, the same model may be fetched again.</summary>
    public bool Agreed(ModelInfo model) => (store.Get(AgreedKey) ?? "").Split('|').Contains(model.Name);

    public void Agree(ModelInfo model)
    {
        if (Agreed(model)) return;
        store.Set(AgreedKey, string.Join('|', [.. (store.Get(AgreedKey) ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries), model.Name]));
        Changed?.Invoke();
    }

    /// <summary>Asks the model and passes on its text as it is written. Returns why it ended: "stop", or "length" at the limit.</summary>
    public Task<string> AskAsync(ModelInfo model, IReadOnlyList<AiChatMessage> messages, Action<string> onText, Action<AiChatUsage> onUsage, CancellationToken stop) =>
        worker.ChatStreamAsync(model.Name, messages, new AiGenerationOptions { MaxOutputTokens = model.LongestAnswer, Strategy = "top_p", Temperature = 0.7f, TopP = 0.9f, RepetitionPenalty = 1.05f }, onText, null, stop, onUsage);

    /// <summary>What the worker is doing, in words, while no text has arrived yet. Null when it does not say.</summary>
    public async Task<(string Text, int Percent)?> ProgressAsync() =>
        await worker.GetProgressAsync() is { Idle: false } p ? (p.Describe(), p.Indeterminate ? -1 : p.Percent) : null;

    /// <summary>The names of the models that are completely on this device.</summary>
    public async Task<HashSet<string>> OnDeviceAsync()
    {
        var complete = (await source.Store.ListAsync()).Where(e => e.Complete).Select(e => e.Key).ToHashSet();
        return ModelCatalogue.All.Where(m => complete.Contains(source.CacheKey(m.Repo, m.File))).Select(m => m.Name).ToHashSet();
    }

    /// <summary>Removes the downloaded file, and the agreement with it: the next use asks again.</summary>
    public async Task DeleteAsync(ModelInfo model)
    {
        await source.Store.RemoveAsync(source.CacheKey(model.Repo, model.File));
        store.Set(AgreedKey, string.Join('|', (store.Get(AgreedKey) ?? "").Split('|').Where(n => n != model.Name)));
        Changed?.Invoke();
    }
}
