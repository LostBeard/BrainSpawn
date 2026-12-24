using System.Text.Json;
using BrainSpawn.Brain;
using BrainSpawn.Hive;
using BrainSpawn.Web.Services;
using SpawnDev.AI;

namespace BrainSpawn.Web.Brain;

/// <summary>The app's way to the models: which one is chosen, which downloads the user agreed to, and asking it.</summary>
public sealed class BrainClient(IEngine engine, LocalStore store, IHive hive)
{
    const string ModelKey = "brainspawn.model", AgreedKey = "brainspawn.models.agreed";
    Task? _looking;
    Dictionary<string, ModelState> _states = [];

    public event Action? Changed;

    ModelInfo _chosen = ModelCatalogue.Find(store.Get(ModelKey)) ?? ModelCatalogue.Default;
    string? _preferred;

    /// <summary>The one that answers now: what the open chat's assistant prefers, or the one chosen for chats.</summary>
    public ModelInfo Model => Find(_preferred) ?? (Missing is null || _chosen.On is not null || store.Get(ModelKey) is not null ? _chosen : OnOthers.FirstOrDefault(IsHere) ?? OnOthers.FirstOrDefault() ?? _chosen);

    /// <summary>The one for chats that prefer no other.</summary>
    public ModelInfo Chosen => _chosen;

    /// <summary>The wanted model is not known yet: those that were added are known only once the device has been looked at. Until then <see cref="Model"/> is another one.</summary>
    public bool Finding => !Looked && (_preferred ?? store.Get(ModelKey)) is { } wanted && Find(wanted) is null;

    /// <summary>For the open chat only. Null: the one chosen for chats.</summary>
    public void Prefer(string? name)
    {
        if (name == _preferred) return;
        _preferred = name;
        Changed?.Invoke();
    }

    /// <summary>Models from Hugging Face that the user has added. Known after <see cref="LookAsync"/>, as the next ones.</summary>
    public IReadOnlyList<ModelInfo> Added { get; private set; } = [];

    /// <summary>Models that other programs have downloaded to this device. In the desktop app only.</summary>
    public IReadOnlyList<ModelInfo> FromOthers { get; private set; } = [];

    /// <summary>What a model may take, in bytes, or 0 when nobody knows.</summary>
    public long Memory { get; private set; }

    /// <summary>Models on the other devices of the hive, also on those that are not connected just now.</summary>
    public IReadOnlyList<ModelInfo> OnOthers { get; private set; } = [];

    /// <summary>The other device that has a model. Null when it is on this one.</summary>
    public HiveDevice? Place(ModelInfo model) => model.On is { } id ? hive.State.Devices.Find(d => d.Id == id) : null;

    /// <summary>It is on this device, or on one that is connected.</summary>
    public bool IsHere(ModelInfo model) => model.On is null || Place(model) is { Here: true };

    public ModelInfo? Find(string? name) => ModelCatalogue.Find(name) ?? Added.Concat(FromOthers).Concat(OnOthers).FirstOrDefault(m => m.Name == name);

    void OnHive()
    {
        OnOthers = [.. hive.State.Devices.Where(d => !d.Me).SelectMany(d => (d.Offer?.Models ?? []).Select(m => m.At(d.Id, d.Name)))];
        FindChosen();
        Changed?.Invoke();
    }

    public ModelState? StateOf(ModelInfo model) => _states.GetValueOrDefault(model.Name);

    public bool TooLarge(ModelInfo model) => model.On is null && (StateOf(model)?.TooLarge ?? (Memory > 0 && model.MemoryWith(ModelCatalogue.ShortestChat) > Memory));

    /// <summary>Whether a model is being downloaded, or waits for that.</summary>
    public bool Downloading => _states.Values.Any(s => s.Download is { Error: null });

    /// <summary>For all chats from now on. But where an assistant prefers one, only for that chat.</summary>
    public void Choose(ModelInfo model)
    {
        if (_preferred is not null) _preferred = model.Name;
        else
        {
            _chosen = model;
            store.Set(ModelKey, model.Name);
        }
        Changed?.Invoke();
    }

    /// <summary>True once <see cref="LookAsync"/> has settled what suits the device.</summary>
    public bool Looked { get; private set; }

    /// <summary>Why no model can run here, or null. Known after <see cref="LookAsync"/>.</summary>
    public string? Missing { get; private set; }

    /// <summary>Why the chosen model cannot answer, or null. One on another device needs nothing of this one.</summary>
    public string? Blocked => Model.On is null ? Missing : null;

    /// <summary>The chip that runs the models, when its name is known.</summary>
    public string? Device { get; private set; }

    /// <summary>Looks at the device once: can it run models, and which one suits it, unless the user has chosen one already.</summary>
    public Task LookAsync() => _looking ??= LookOnceAsync();

    async Task LookOnceAsync()
    {
        hive.Changed += OnHive;
        await Task.WhenAny(hive.Known, Task.Delay(5000));
        OnHive();
        try
        {
            var state = await engine.LookAsync();
            (Missing, Device, Memory) = (state.Missing, state.Device, state.Memory);
            try { await OnDeviceAsync(); }
            catch (Exception ex) { Console.WriteLine($"[storage] what is here is unknown: {ex.Message}"); } // then nothing is, until the user agrees to a download
            if (store.Get(ModelKey) is null && state.Large && await ShortOfRoomAsync(ModelCatalogue.ForLargeDevices) is null && store.Get(ModelKey) is null) _chosen = ModelCatalogue.ForLargeDevices; // the user may have chosen meanwhile
        }
        catch (Exception ex) { Missing = "The device could not be examined: " + ex.Message; }
        Looked = true;
        Changed?.Invoke();
    }

    /// <summary>
    /// Whether a model can be used without asking. Nothing is downloaded before the user has agreed to that model's size, and an agreement lasts: if the browser clears its
    /// storage, the same model may be fetched again. A model that is complete on this device, ours or another program's, needs none. That is looked up anew, because the file may have
    /// been deleted since.
    /// </summary>
    public async Task<bool> AgreedAsync(ModelInfo model)
    {
        if (model.On is not null || AgreedToDownload(model)) return true;
        try { await OnDeviceAsync(); }
        catch (Exception ex) { Console.WriteLine($"[storage] what is here is unknown: {ex.Message}"); return false; }
        return AgreedToDownload(model) || StateOf(model) is { Complete: true };
    }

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
        if (model.On is not null) return null;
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

    public Task<string> AskAsync(ModelInfo model, IReadOnlyList<AiChatMessage> messages, AiGenerationOptions options, Action<string>? onThought, Action<string> onText, Action<AiChatUsage> onUsage, CancellationToken stop, IReadOnlyList<string>? tools = null, Action<AiToolCall>? onCall = null) =>
        model.On is { } device ? AskOtherAsync(device, model, messages, options, onThought, onText, onUsage, stop, tools, onCall) : engine.AskAsync(model, messages, options, onThought, onText, onUsage, stop, tools, onCall);

    async Task<string> AskOtherAsync(string device, ModelInfo model, IReadOnlyList<AiChatMessage> messages, AiGenerationOptions options, Action<string>? onThought, Action<string> onText, Action<AiChatUsage> onUsage, CancellationToken stop, IReadOnlyList<string>? tools, Action<AiToolCall>? onCall)
    {
        var answer = new OllamaWords.Answer(onThought, onText, onUsage, onCall);
        Exception? wrong = null;
        await hive.AskAsync(device, "POST", "/api/chat", OllamaWords.Question(model.NameThere, messages, options, onThought is not null, tools), line =>
        {
            try { if (wrong is null) answer.Read(line); }
            catch (Exception ex) { wrong = ex; } // not in the hands of whoever delivers the lines
        }, stop);
        if (wrong is not null) throw wrong;
        return answer.Reason ?? throw new HttpRequestException("The answer broke off.");
    }

    /// <summary>Asks an assistant that lives on another device. It answers there, with what it is told, knows and can do there.</summary>
    /// <param name="onLine">Gets the answer, piece by piece.</param>
    public async Task AskAssistantAsync(Assistant who, AssistantQuestion question, Action<AssistantLine> onLine, CancellationToken stop)
    {
        var (wrong, ended) = ((Exception?)null, false);
        await hive.AskAsync(who.On!, "POST", AssistantDesk.Ask, JsonSerializer.Serialize(question, DeskJson.Default.AssistantQuestion), text =>
        {
            if (wrong is not null) return;
            try
            {
                var line = JsonSerializer.Deserialize(text, DeskJson.Default.AssistantLine)!;
                if (line.Error is { } error) throw new IOException(error);
                ended |= line.Reason is not null;
                onLine(line);
            }
            catch (Exception ex) { wrong = ex; }
        }, stop);
        if (wrong is not null) throw wrong;
        if (!ended) throw new HttpRequestException("The answer broke off.");
    }

    /// <summary>Tells it whether it may use the tool it has asked for.</summary>
    public Task AllowAsync(Assistant who, ToolAnswer answer, CancellationToken stop) => hive.AskAsync(who.On!, "POST", AssistantDesk.Allow, JsonSerializer.Serialize(answer, DeskJson.Default.ToolAnswer), _ => { }, stop);

    /// <inheritdoc cref="IEngine.HearAsync"/>
    public Task<string> HearAsync(SpawnDev.SpawnJS.JSObjects.Float32Array sound, string language) => engine.HearAsync(sound, language);

    /// <summary>What the engine is doing, in words, while no text has arrived yet. Null when it does not say.</summary>
    public async Task<(string Text, int Percent)?> ProgressAsync(ModelInfo model)
    {
        if (model.On is { } device)
        {
            if (Place(model) is not { Here: true } place) return ($"Looking for {Place(model)?.Name ?? "the other device"}", -1);
            return (await ProgressThereAsync(device))?.Phase == "load" ? ($"{place.Name} gets the model ready", -1) : null;
        }
        return await engine.ProgressAsync() switch
        {
            { Phase: "download", TotalBytes: > 0 } p => ($"Downloading {p.BytesReceived / 1e6:0} of {p.TotalBytes / 1e6:0} MB{Left(p.SecondsRemaining)}", p.Percent),
            { Phase: "download" } => ("Downloading", -1),
            { Phase: "load" } => ("Getting the model ready", -1),
            _ => null,
        };
    }

    async Task<AiProgress?> ProgressThereAsync(string device)
    {
        AiProgress? progress = null;
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try { await hive.AskAsync(device, "GET", "/ai/progress", null, line => progress = System.Text.Json.JsonSerializer.Deserialize(line, EngineJson.Default.AiProgress), limit.Token); }
        catch (Exception ex) when (ex is IOException or HttpRequestException or OperationCanceledException or System.Text.Json.JsonException) { } // no information is no failure
        return progress;
    }

    public static string Left(double? seconds) => seconds switch { null => "", < 90 => $", about {Math.Max(1, seconds.Value):0} s left", _ => $", about {seconds / 60:0} min left" };

    /// <summary>What is on this device, by model name. A download that was broken off is there too: it goes on where it stopped.</summary>
    public async Task<Dictionary<string, ModelState>> OnDeviceAsync()
    {
        _states = await engine.OnDeviceAsync();
        Added = [.. _states.Values.Where(s => s.Owner is null).Select(s => s.Other).OfType<ModelInfo>()];
        FromOthers = [.. _states.Values.Where(s => s.Owner is not null).Select(s => s.Other).OfType<ModelInfo>()];
        // The chosen one may be another program's, which is known only now. If that program has deleted it, the first of ours takes its place until it is back.
        FindChosen();
        Changed?.Invoke();
        return _states;
    }

    void FindChosen()
    {
        if (Find(store.Get(ModelKey)) is { } chosen) _chosen = chosen;
        else if (Find(_chosen.Name) is null) _chosen = ModelCatalogue.Default;
    }

    /// <summary>Starts the download the user has just asked for, of one of our models or of another one from Hugging Face. Throws an <see cref="IOException"/> with a sentence when it cannot.</summary>
    public async Task DownloadAsync(ModelInfo model)
    {
        if (ModelCatalogue.Known(model.Name) is null) await engine.AddAsync(model);
        if (await ShortOfRoomAsync(model) is { } shortage) { await OnDeviceAsync(); throw new IOException(shortage); }
        Agree(model);
        await engine.DownloadAsync(model);
        await OnDeviceAsync();
    }

    public async Task StopDownloadAsync(ModelInfo model)
    {
        await engine.StopDownloadAsync(model);
        await OnDeviceAsync();
    }

    /// <summary>Removes the downloaded file, and the agreement with it: the next use asks again.</summary>
    public async Task DeleteAsync(ModelInfo model)
    {
        await engine.DeleteAsync(model);
        store.Set(AgreedKey, string.Join('|', (store.Get(AgreedKey) ?? "").Split('|').Where(n => n != model.Name)));
        await OnDeviceAsync();
    }
}
