using BrainSpawn.Brain;
using BrainSpawn.Web.Services;
using SpawnDev.AI;

namespace BrainSpawn.Web.Brain;

/// <summary>The app's way to the models: which one is chosen, which downloads the user agreed to, and asking it.</summary>
public sealed class BrainClient(IEngine engine, LocalStore store)
{
    const string ModelKey = "brainspawn.model", AgreedKey = "brainspawn.models.agreed";
    Task? _looking;
    Dictionary<string, ModelState> _states = [];

    public event Action? Changed;

    public ModelInfo Model { get; private set; } = ModelCatalogue.Find(store.Get(ModelKey)) ?? ModelCatalogue.Default;

    /// <summary>Models that other programs have downloaded to this device, and that run on it. Known after <see cref="LookAsync"/>, in the desktop app only.</summary>
    public IReadOnlyList<ModelInfo> Others { get; private set; } = [];

    public ModelInfo? Find(string? name) => ModelCatalogue.Find(name) ?? Others.FirstOrDefault(m => m.Name == name);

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

    /// <summary>The chip that runs the models, when its name is known.</summary>
    public string? Device { get; private set; }

    /// <summary>Looks at the device once: can it run models, and which one suits it, unless the user has chosen one already.</summary>
    public Task LookAsync() => _looking ??= LookOnceAsync();

    async Task LookOnceAsync()
    {
        try
        {
            var state = await engine.LookAsync();
            (Missing, Device) = (state.Missing, state.Device);
            try { await OnDeviceAsync(); }
            catch (Exception ex) { Console.WriteLine($"[storage] what is here is unknown: {ex.Message}"); } // then nothing is, until the user agrees to a download
            if (store.Get(ModelKey) is null && state.Large && await ShortOfRoomAsync(ModelCatalogue.ForLargeDevices) is null && store.Get(ModelKey) is null) Model = ModelCatalogue.ForLargeDevices; // the user may have chosen meanwhile
        }
        catch (Exception ex) { Missing = "The device could not be examined: " + ex.Message; }
        Looked = true;
        Changed?.Invoke();
    }

    /// <summary>Nothing is downloaded before the user has agreed to that model's size. This is about the agreement, not about what is on the device:
    /// if the browser clears its storage, the same model may be fetched again.</summary>
    public bool Agreed(ModelInfo model) => _states.GetValueOrDefault(model.Name)?.Owner is not null || AgreedToDownload(model); // another program has it already

    bool AgreedToDownload(ModelInfo model) => (store.Get(AgreedKey) ?? "").Split('|').Contains(model.Name);

    public void Agree(ModelInfo model)
    {
        if (AgreedToDownload(model)) return;
        store.Set(AgreedKey, string.Join('|', [.. (store.Get(AgreedKey) ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries), model.Name]));
        _ = Room.KeepAsync();
        Changed?.Invoke();
    }

    /// <summary>Null when the model is here already or fits. Otherwise a sentence that says what to do.</summary>
    public async Task<string?> ShortOfRoomAsync(ModelInfo model)
    {
        try
        {
            var shortage = await engine.ShortageAsync(model);
            if (shortage is null) return null;
            if (shortage is Shortage.Memory) return $"{model.Title} is too large for the memory of {Device ?? "this device"}. Choose a smaller model.";
            return $"{model.Title} needs {model.Size}, and there is not that much left for BrainSpawn. A private window gets little room. Otherwise free some space on the disk, or choose a smaller model.";
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[storage] the room is unknown: {ex.Message}");
            return null; // then the download itself will tell
        }
    }

    public Task<string> AskAsync(ModelInfo model, IReadOnlyList<AiChatMessage> messages, Action<string> onText, Action<AiChatUsage> onUsage, CancellationToken stop) =>
        engine.AskAsync(model, messages, onText, onUsage, stop);

    /// <summary>What the engine is doing, in words, while no text has arrived yet. Null when it does not say.</summary>
    public async Task<(string Text, int Percent)?> ProgressAsync() =>
        await engine.ProgressAsync() switch
        {
            { Phase: "download", TotalBytes: > 0 } p => ($"Downloading {p.BytesReceived / 1e6:0} of {p.TotalBytes / 1e6:0} MB{Left(p.SecondsRemaining)}", p.Percent),
            { Phase: "download" } => ("Downloading", -1),
            { Phase: "load" } => ("Getting the model ready", -1),
            _ => null,
        };

    static string Left(double? seconds) => seconds switch { null => "", < 90 => $", about {Math.Max(1, seconds.Value):0} s left", _ => $", about {seconds / 60:0} min left" };

    /// <summary>What is on this device, by model name. A download that was broken off is there too: it goes on where it stopped.</summary>
    public async Task<Dictionary<string, ModelState>> OnDeviceAsync()
    {
        _states = await engine.OnDeviceAsync();
        Others = [.. _states.Values.Where(s => !s.TooLarge).Select(s => s.Other).OfType<ModelInfo>()];
        // The chosen one may be another program's, which is known only now. If that program has deleted it, the first of ours takes its place until it is back.
        if (Find(store.Get(ModelKey)) is { } chosen) Model = chosen;
        else if (Find(Model.Name) is null) Model = ModelCatalogue.Default;
        Changed?.Invoke();
        return _states;
    }

    /// <summary>Removes the downloaded file, and the agreement with it: the next use asks again.</summary>
    public async Task DeleteAsync(ModelInfo model)
    {
        await engine.DeleteAsync(model);
        store.Set(AgreedKey, string.Join('|', (store.Get(AgreedKey) ?? "").Split('|').Where(n => n != model.Name)));
        Changed?.Invoke();
    }
}
