using BrainSpawn.Web.Device;
using BrainSpawn.Web.Services;
using SpawnDev.AI;
using SpawnDev.AI.Server;
using SpawnDev.ILGPU.ML.Hub;

namespace BrainSpawn.Web.Brain;

/// <summary>
/// The page's way to the models: which one is chosen, which downloads the user agreed to, and asking it. The models run in a worker, one for
/// all tabs where the browser allows that, so the page stays responsive.
/// </summary>
public sealed class BrainClient(AiWorkerClient worker, HubModelSource source, LocalStore store, DeviceFit device)
{
    const string ModelKey = "brainspawn.model", AgreedKey = "brainspawn.models.agreed";
    const long SpareRoom = 100_000_000; // for chats, and because a browser clears everything when it runs out

    public event Action? Changed;

    public ModelInfo Model { get; private set; } = ModelCatalogue.Find(store.Get(ModelKey)) ?? ModelCatalogue.Default;

    public void Choose(ModelInfo model)
    {
        Model = model;
        store.Set(ModelKey, model.Name);
        Changed?.Invoke();
    }

    /// <summary>True once <see cref="LookAsync"/> has settled what suits the device.</summary>
    public bool Looked { get; private set; }

    /// <summary>Why no model can run here, or null. Known after <see cref="LookAsync"/>.</summary>
    public string? Missing { get; private set; }

    /// <summary>Looks at the device once: can it run models, and which one suits it, unless the user has chosen one already.</summary>
    public async Task LookAsync()
    {
        var fit = await device.LookAsync();
        Missing = fit.CanCompute ? null : "This browser cannot use the graphics chip for computing (WebGPU), which the models need. A current Chrome or Edge can, on most devices.";
        if (store.Get(ModelKey) is null && fit.Large && await ShortOfRoomAsync(ModelCatalogue.ForLargeDevices) is null && store.Get(ModelKey) is null) Model = ModelCatalogue.ForLargeDevices; // the user may have chosen meanwhile
        Looked = true;
        Changed?.Invoke();
    }

    /// <summary>Nothing is downloaded before the user has agreed to that model's size. This is about the agreement, not about what is on the device:
    /// if the browser clears its storage, the same model may be fetched again.</summary>
    public bool Agreed(ModelInfo model) => (store.Get(AgreedKey) ?? "").Split('|').Contains(model.Name);

    public void Agree(ModelInfo model)
    {
        if (Agreed(model)) return;
        store.Set(AgreedKey, string.Join('|', [.. (store.Get(AgreedKey) ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries), model.Name]));
        _ = Room.KeepAsync();
        Changed?.Invoke();
    }

    /// <summary>Null when the model is here already or fits. Otherwise a sentence that says what to do.</summary>
    public async Task<string?> ShortOfRoomAsync(ModelInfo model)
    {
        try
        {
            var here = await FileAsync(model);
            if (here.Complete || await Room.FitsAsync(model.Bytes - here.SizeBytes + Math.Min(model.Bytes, SpareRoom))) return null;
            return $"{model.Title} needs {model.Size}, and there is not that much left for BrainSpawn. A private window gets little room. Otherwise free some space on the disk, or choose a smaller model.";
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[storage] the room is unknown: {ex.Message}");
            return null; // then the download itself will tell
        }
    }

    async Task<ModelStoreEntry> FileAsync(ModelInfo model) => (await source.Store.ListAsync()).FirstOrDefault(e => e.Key == source.CacheKey(model.Repo, model.File));

    /// <summary>Asks the model and passes on its text as it is written. Returns why it ended: "stop", or "length" at the limit.</summary>
    public Task<string> AskAsync(ModelInfo model, IReadOnlyList<AiChatMessage> messages, Action<string> onText, Action<AiChatUsage> onUsage, CancellationToken stop) =>
        worker.ChatStreamAsync(model.Name, messages, new AiGenerationOptions { MaxOutputTokens = model.LongestAnswer, Strategy = "top_p", Temperature = 0.7f, TopP = 0.9f, RepetitionPenalty = 1.05f }, onText, null, stop, onUsage);

    /// <summary>What the worker is doing, in words, while no text has arrived yet. Null when it does not say.</summary>
    public async Task<(string Text, int Percent)?> ProgressAsync() =>
        await worker.GetProgressAsync() switch
        {
            { Phase: "download", TotalBytes: > 0 } p => ($"Downloading {p.BytesReceived / 1e6:0} of {p.TotalBytes / 1e6:0} MB{Left(p.SecondsRemaining)}", p.Percent),
            { Phase: "download" } => ("Downloading", -1),
            { Phase: "load" } => ("Getting the model ready", -1),
            _ => null,
        };

    static string Left(double? seconds) => seconds switch { null => "", < 90 => $", about {Math.Max(1, seconds.Value):0} s left", _ => $", about {seconds / 60:0} min left" };

    /// <summary>What is on this device, by model name. A download that was broken off is there too: it goes on where it stopped.</summary>
    public async Task<Dictionary<string, ModelStoreEntry>> OnDeviceAsync()
    {
        var files = (await source.Store.ListAsync()).ToDictionary(e => e.Key);
        return ModelCatalogue.All.Where(m => files.ContainsKey(source.CacheKey(m.Repo, m.File))).ToDictionary(m => m.Name, m => files[source.CacheKey(m.Repo, m.File)]);
    }

    /// <summary>Removes the downloaded file, and the agreement with it: the next use asks again.</summary>
    public async Task DeleteAsync(ModelInfo model)
    {
        await source.Store.RemoveAsync(source.CacheKey(model.Repo, model.File));
        store.Set(AgreedKey, string.Join('|', (store.Get(AgreedKey) ?? "").Split('|').Where(n => n != model.Name)));
        Changed?.Invoke();
    }
}
