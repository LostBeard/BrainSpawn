using System.Text.Json;
using BrainSpawn.Brain;
using BrainSpawn.Hive;
using BrainSpawn.Web.Services;
using SpawnDev.AI;

namespace BrainSpawn.Web.Brain;

/// <summary>The app's way to the models: which one is chosen, which downloads the user agreed to, and asking it.</summary>
public sealed class BrainClient(IEngine engine, LocalStore store, IHive hive, IProviders providers)
{
    const string ModelKey = "brainspawn.model", AgreedKey = "brainspawn.models.agreed", SpeedsKey = "brainspawn.models.speeds";
    Task? _looking;
    Dictionary<string, ModelState> _states = [];

    public event Action? Changed;

    ModelInfo _chosen = ModelCatalogue.Find(store.Get(ModelKey)) ?? ModelCatalogue.Default;
    string? _preferred;

    /// <summary>The one that answers now: what the open chat's assistant prefers, or the one chosen for chats.</summary>
    public ModelInfo Model => Find(_preferred) ?? (Missing is null || _chosen.On is not null || store.Get(ModelKey) is not null ? _chosen : OnOthers.FirstOrDefault(IsHere) ?? OnOthers.FirstOrDefault() ?? (Crawls ? ModelCatalogue.ForProcessorsInBrowsers : _chosen));

    /// <summary>The one for chats that prefer no other.</summary>
    public ModelInfo Chosen => _chosen;

    /// <summary>
    /// The model is not known yet. Those that were added are known only once the device has been looked at, and who has chosen none gets the one that suits the device.
    /// Until then <see cref="Model"/> is another one.
    /// </summary>
    public bool Finding => !Looked && ((_preferred ?? store.Get(ModelKey)) is not { } wanted || Find(wanted) is null);

    /// <summary>For the open chat only. Null: the one chosen for chats.</summary>
    public void Prefer(string? name)
    {
        if (name == _preferred) return;
        _preferred = name;
        Changed?.Invoke();
    }

    /// <summary>Models from Hugging Face that the user has added. Known after <see cref="LookAsync"/>, as the next ones.</summary>
    public IReadOnlyList<ModelInfo> Added { get; private set; } = [];

    /// <summary>What assistants of this device, and of the others, have learned. It is not on any list, and answers only for them.</summary>
    IReadOnlyList<ModelInfo> _private = [], _privateThere = [];

    /// <summary>Models that are on this device without BrainSpawn: other programs have downloaded them, or they are in a folder of the user's own. In the desktop app only.</summary>
    public IReadOnlyList<ModelInfo> FromOthers { get; private set; } = [];

    /// <summary>The same, but the engine cannot run them. The Models page says why.</summary>
    public IReadOnlyList<ModelInfo> Unusable { get; private set; } = [];

    /// <summary>What a model may take, in bytes, or 0 when nobody knows.</summary>
    public long Memory { get; private set; }

    /// <summary>The computer's own memory, and what is free on its disk. 0 in a browser, which does not tell.</summary>
    public long Ram { get; private set; }
    public long Free { get; private set; }

    bool _unknown, _large, _drafts;

    /// <summary>The system gives a page no more than this, in bytes. 0: no such limit is known.</summary>
    public long Most { get; private set; }

    /// <summary>What a download of it brings to this device, in words.</summary>
    public string SizeOf(ModelInfo model) => ModelInfo.InWords(model.DownloadOn(_drafts));

    /// <summary>The same for the device that is looked at.</summary>
    public string SizeThere(ModelInfo model) => ModelInfo.InWords(model.DownloadOn(Shown is { Offer: { } offer } ? offer.Drafts : _drafts));

    /// <summary>What still comes for a model that is here already: the part that sees, the small one that guesses ahead, or both.</summary>
    public string SizeOfRest(ModelInfo model) => ModelInfo.InWords(StateOf(model) is { } state ? (state.Sees ? 0 : model.EyesBytes) + (state.LacksDrafts ? model.DraftsBytes : 0) : 0);

    /// <summary>How large a picture may be for a model, in pixels. Each 1,024 of them are about one token: a picture must leave room for the chat, and on a small chip a large one takes minutes (GeForce 940MX, Qwen3.5 0.8B: 5 s for 0.3 megapixels, 27 s for 1.2).</summary>
    public int PixelsFor(ModelInfo model) => Math.Min((model.On is null ? _large : Place(model)?.Offer is { Memory: >= 4_000_000_000 }) ? 4 << 20 : 1 << 20, Math.Min(Grows(model) ? ModelCatalogue.ShortestChat : ReadsAtOnce(model), 1 << 20) / 4 * 1024);

    /// <summary>Nobody can say how much memory the device has that is looked at. False as well while the app has not answered yet.</summary>
    public bool UnknownThere => Shown is { Offer: { } offer } ? offer.Memory == 0 : _unknown;

    /// <summary>Models on the other devices of the hive, also on those that are not connected just now.</summary>
    public IReadOnlyList<ModelInfo> OnOthers { get; private set; } = [];

    /// <summary>Those that several devices have, this one included: the hive finds the fastest for each answer.</summary>
    public IReadOnlyList<ModelInfo> Anywhere { get; private set; } = [];

    /// <summary>Whether it is on this device, and could answer.</summary>
    bool IsOurs(string name) => (Missing is null || Crawls) && StateOf(name) is { Complete: true };

    /// <summary>The other devices that have it.</summary>
    public IEnumerable<HiveDevice> With(ModelInfo model) => hive.State.Devices.Where(d => !d.Me && d.Offer?.Models.Exists(m => m.Name == model.NameThere) == true);

    /// <summary>The other device that has a model. Null when it is on this one.</summary>
    public HiveDevice? Place(ModelInfo model) => model.On is { } id ? hive.State.Devices.Find(d => d.Id == id) : null;

    /// <summary>Who runs models for the user elsewhere, and the models of theirs that the user has chosen. Known after <see cref="LookAsync"/>.</summary>
    public IReadOnlyList<Provider> Providers { get; private set; } = [];
    public IReadOnlyList<ModelInfo> Outside { get; private set; } = [];
    bool _asked;

    /// <summary>The provider that runs a model. Null: no provider does.</summary>
    public Provider? ProviderOf(ModelInfo model) => model.ProviderId is { } id ? Providers.FirstOrDefault(p => p.Id == id) : null;

    async Task LookAtProvidersAsync()
    {
        Providers = await providers.ProvidersAsync();
        Outside = [.. Providers.Where(p => !p.Off).SelectMany(p => (p.Models ?? []).Select(m => ModelInfo.Online(p, m)))];
        _asked = true;
    }

    public async Task SaveProviderAsync(Provider provider)
    {
        await providers.SaveAsync(provider);
        await LookAtProvidersAsync();
        FindChosen();
        Changed?.Invoke();
    }

    public async Task RemoveProviderAsync(string id)
    {
        await providers.RemoveAsync(id);
        await LookAtProvidersAsync();
        FindChosen();
        Changed?.Invoke();
    }

    /// <summary>It is on this device, or on one that is connected, or at a provider.</summary>
    public bool IsHere(ModelInfo model) => model.On is null || model.ProviderId is not null || (model.IsAnywhere ? IsOurs(model.NameThere) || With(model).Any(d => d.Here) : Place(model) is { Here: true });

    public ModelInfo? Find(string? name) => ModelInfo.AnywhereName(name) is { } wherever ? Anywhere.FirstOrDefault(m => m.Name == name) ?? (Ours(wherever) ?? OnOthers.FirstOrDefault(m => m.NameThere == wherever))?.AtAny() // one of its devices may be gone just now
        : Ours(name) ?? OnOthers.Concat(_privateThere).Concat(Outside).FirstOrDefault(m => m.Name == name);

    ModelInfo? Ours(string? name) => ModelCatalogue.Find(name) ?? Added.Concat(FromOthers).Concat(_private).FirstOrDefault(m => m.Name == name);

    void OnHive()
    {
        var there = hive.State.Devices.Where(d => !d.Me).SelectMany(d => (d.Offer?.Models ?? []).Select(m => m.At(d.Id, d.Name))).ToLookup(m => m.Private);
        (OnOthers, _privateThere) = ([.. there[false]], [.. there[true]]);
        FindAnywhere();
        FindChosen();
        Changed?.Invoke();
    }

    void FindAnywhere() => Anywhere = [.. OnOthers.GroupBy(m => m.NameThere).Where(g => g.Count() > 1 || IsOurs(g.Key))
        .Select(g => g.First().AtAny() with { LongestChat = g.Select(m => m.LongestChat).Concat(StateOf(g.Key) is { Chat: > 0 } here ? [here.Chat] : []).Min() })];

    ModelState? StateOf(string name) => _states.GetValueOrDefault(name);
    public ModelState? StateOf(ModelInfo model) => StateOf(model.Name);

    /// <summary>In tokens, what a model reads at once where it runs, its answer included.</summary>
    public int ReadsAtOnce(ModelInfo model) => model.On is null && StateOf(model) is { Chat: > 0 } here ? here.Chat : model.On is null && !Grows(model) ? Math.Min(model.LongestChat, ModelCatalogue.ShortestChat) : model.LongestChat;

    /// <summary>Whether it is loaded again with a longer chat when it needs one. How far that goes, <see cref="ReadsAtOnce"/> says.</summary>
    public bool Grows(ModelInfo model) => model.On is null && !model.IsAnywhere && engine.Grows && StateOf(model)?.Choice is not { Chat: > 0 };

    /// <summary>What it has room for now, without being loaded again.</summary>
    public int ReadsNow(ModelInfo model) => Grows(model) ? Math.Min(model.LongestChat, StateOf(model)?.Run?.Chat is > 0 and var now ? now : ModelCatalogue.ShortestChat) : ReadsAtOnce(model);

    /// <summary>Whether <see cref="ReadsAtOnce"/> is certain, and not the least that can be expected. In a browser the brain says it after its start, with the first answer.</summary>
    public bool KnowsWhatItReads(ModelInfo model) => model.On is not null || Grows(model) || StateOf(model) is { Chat: > 0 } || model.LongestChat <= ModelCatalogue.ShortestChat;

    /// <summary>It is estimated to need more memory than there is for models. That is a warning and forbids nothing: the estimate can be wrong, and some drivers help out with ordinary memory.</summary>
    public bool TooLarge(ModelInfo model) => model.On is null && (StateOf(model) is { } state && Memory > 0 ? state.TooLarge : IsTooLarge(model, Memory > 0 ? Memory : Most));

    static bool IsTooLarge(ModelInfo model, long memory) => memory > 0 && model.MemoryWith(ModelCatalogue.ShortestChat) > memory;

    /// <summary>Where something can be made with this model now: on this device, and on those of the hive that are connected and do so for others.</summary>
    public IEnumerable<ModelInfo> Makers(ModelInfo model)
    {
        if (IsOurs(model.Name)) yield return model;
        if (!hive.TakesFiles) yield break;
        foreach (var device in hive.State.Devices)
            if (device is { Me: false, Here: true, Offer.Makes: { } makes } && makes.Contains(model.Name)) yield return model.At(device.Id, device.Name);
    }

    /// <summary>What another device of the hive is called. Null when it is none, or not any more.</summary>
    public string? NameOf(string? device) => device is null ? null : hive.State.Devices.Find(d => d.Id == device)?.Name;

    // ------------------------------------------------------------------ models on their way to another device

    string? _shown;

    /// <summary>The other devices that this one may have download models.</summary>
    public IEnumerable<HiveDevice> Takers => hive.State.Devices.Where(d => d is { Me: false, Here: true, Offer.Takes: true });

    /// <summary>The one whose models are looked at. Null: this device.</summary>
    public HiveDevice? Shown => Takers.FirstOrDefault(d => d.Id == _shown);

    public void Show(string? device)
    {
        _shown = device;
        Changed?.Invoke();
    }

    /// <summary>What there is of a model on the device that is looked at.</summary>
    public ModelState? StateThere(ModelInfo model)
    {
        if (Shown is not { Offer: { } offer }) return StateOf(model);
        if (offer.Models.Find(m => m.Name == model.Name) is { } there) return new(model.Name, there.Bytes, true, true, Chat: there.LongestChat);
        return offer.Coming?.Find(c => c.Model.Name == model.Name) is { } coming ? new(model.Name, coming.State.Done, false, true, Download: coming.State) : null;
    }

    /// <summary>How much memory models may take on the device that is looked at. 0: unknown, as in a browser.</summary>
    public long MemoryThere => Shown is { Offer: { } offer } ? offer.Memory : Memory;

    public bool TooLargeThere(ModelInfo model) => Shown is { Offer: { } offer } ? IsTooLarge(model, offer.Memory) : TooLarge(model);

    /// <summary>The model as it is used from here.</summary>
    public ModelInfo There(ModelInfo model) => Shown is { } device ? model.At(device.Id, device.Name) : model;

    async Task TellAsync(HiveDevice device, string path, ModelInfo model)
    {
        string? wrong = null;
        await hive.AskAsync(device.Id, "POST", path, JsonSerializer.Serialize(model, HiveJson.Default.ModelInfo), line =>
        {
            using var json = JsonDocument.Parse(line);
            if (json.RootElement.TryGetProperty("error", out var error)) wrong = error.ToString();
        }, default);
        if (wrong is not null) throw new IOException(wrong);
    }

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

    /// <summary>What keeps models from running here as they should, or null. Known after <see cref="LookAsync"/>.</summary>
    public string? Missing { get; private set; }

    /// <summary>Why the chosen model cannot answer, or null. One on another device needs nothing of this one.</summary>
    public string? Blocked => Model.On is null && !Crawls ? Missing : null;

    /// <summary>The browser can't use a graphics chip, see <see cref="Missing"/>. Chat models run on the processor all the same, if they are small: about one word in 5 seconds on a good phone. Nothing else does.</summary>
    public bool Crawls { get; private set; }

    /// <summary>The model that answers now does it that way.</summary>
    public bool Crawling => Crawls && Model is { On: null, Bytes: > 10_000_000 };

    /// <summary>There is no graphics chip for the models of this device, or the user wants the processor.</summary>
    public bool OnProcessor => Missing is null && Device == BrainState.Processor;

    /// <summary>The model that answers now takes minutes for that. The toy is quick everywhere.</summary>
    public bool Slow => OnProcessor && Model is { On: null, Bytes: > 10_000_000 };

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
            (Missing, Device, Memory, _unknown, _large, Ram, Free, _drafts) = (state.Missing, state.Device, state.Memory, state.Unknown, state.Large, state.Ram, state.Free, state.Drafts);
            (Most, Crawls) = (state.Most, state.Crawls);
            try { await OnDeviceAsync(); }
            catch (Exception ex) { Console.WriteLine($"[storage] what is here is unknown: {ex.Message}"); } // then nothing is, until the user agrees to a download
            if (store.Get(ModelKey) is null && state.Large && await ShortOfRoomAsync(ModelCatalogue.ForLargeDevices) is null && store.Get(ModelKey) is null) _chosen = ModelCatalogue.ForLargeDevices; // the user may have chosen meanwhile
        }
        catch (Exception ex) { Missing = "Couldn't check this device: " + ex.Message; }
        Looked = true;
        Changed?.Invoke();
    }

    /// <summary>The user has chosen another chip. What fits and how fast it is may be different now.</summary>
    public async Task LookAgainAsync()
    {
        await LookAsync();
        var state = await engine.LookAsync();
        (Missing, Device, Memory, _unknown, _large, Ram, Free, _drafts) = (state.Missing, state.Device, state.Memory, state.Unknown, state.Large, state.Ram, state.Free, state.Drafts);
        (Most, Crawls) = (state.Most, state.Crawls);
        await OnDeviceAsync();
        Changed?.Invoke();
    }

    /// <inheritdoc cref="IEngine.ChipGone"/>
    public bool ChipGone => engine.ChipGone;

    /// <inheritdoc cref="IEngine.Restarts"/>
    public int Restarts => engine.Restarts;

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

    /// <summary>Whether the model can be shown pictures, where it runs.</summary>
    public bool Sees(ModelInfo model) => model.IsAnywhere ? StateOf(model.NameThere) is { Sees: true } || hive.State.Devices.Exists(d => d is { Me: false, Here: true } && SeesOn(d, model))
        : ProviderOf(model) is { } outside ? outside.Models?.FirstOrDefault(m => m.Name == model.NameThere)?.Sees != false
        : model.On is { } device ? hive.State.Devices.Find(d => d.Id == device) is { } there && SeesOn(there, model) : StateOf(model) is { Sees: true };

    /// <summary>The models that can be shown pictures and are ready: here, or on a connected device of the hive.</summary>
    public IReadOnlyList<ModelInfo> Seeing => [.. ModelCatalogue.All.Concat(Added).Concat(FromOthers).Where(m => StateOf(m) is { Complete: true, WhyNot: null } && (Sees(m) || LacksEyes(m))), .. OnOthers.Where(m => IsHere(m) && Sees(m)), .. Outside.Where(m => ProviderOf(m)?.Models?.FirstOrDefault(p => p.Name == m.NameThere)?.Sees == true)];

    static bool SeesOn(HiveDevice device, ModelInfo model) => device.Offer?.Seeing?.Contains(model.NameThere) == true;

    /// <summary>The model is here, but not its part that sees. Before BrainSpawn knew that part, a download came without it.</summary>
    public bool LacksEyes(ModelInfo model) => model is { On: null, Eyes: not null } && StateOf(model) is { Complete: true, Sees: false, Owner: null };

    /// <summary>The user has agreed to fetch that, too.</summary>
    static ModelInfo EyesOf(ModelInfo model) => model with { Name = model.Name + "#eyes" };
    public bool AgreedToEyes(ModelInfo model) => AgreedToDownload(EyesOf(model));
    public void AgreeToEyes(ModelInfo model) => Agree(EyesOf(model));

    /// <summary>Downloads a model with everything that belongs to it, and comes back when all of it is here. When it is stopped, what has come stays.</summary>
    public async Task BringAsync(ModelInfo model, CancellationToken stop)
    {
        await engine.DownloadAsync(model);
        try
        {
            while (true)
            {
                await OnDeviceAsync();
                if (StateOf(model)?.Download is not { } load) break;
                if (load.Error is { } error) throw new IOException(error);
                await Task.Delay(300, stop);
            }
        }
        catch
        {
            await engine.StopDownloadAsync(model); // or a failed one would stay in the list of downloads
            throw;
        }
        if (StateOf(model) is not { Complete: true }) throw new IOException("The download was stopped.");
        if (LacksEyes(model)) throw new IOException($"What {model.Title} needs to see pictures didn't arrive. Try again, or ask without a picture.");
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
            return $"{model.Title} needs {SizeOf(model)}, but there isn't enough space left for BrainSpawn. Private windows get very little space. Otherwise, free up some disk space or choose a smaller model.";
        }
        catch (Chat.NoFilesException ex) { return ex.Message; }
        catch (Exception ex)
        {
            Console.WriteLine($"[storage] the room is unknown: {ex.Message}");
            return null; // then the download itself will tell
        }
    }

    /// <summary>Gets a model ready before the first question is sent. Only one that is here: nothing is downloaded, and other devices are left alone.</summary>
    /// <param name="begins">Called when there is something to do.</param>
    /// <returns>False when there is nothing to do.</returns>
    public async Task<bool> WarmAsync(ModelInfo model, string? system, IReadOnlyList<string>? tools, bool think, Action begins)
    {
        await LookAsync();
        if (Missing is not null || model.On is not null || model.IsAnywhere) return false;
        if (StateOf(model) is null) await OnDeviceAsync(); // the page has just been opened
        if (StateOf(model) is not { Complete: true, WhyNot: null }) return false;
        begins();
        await engine.WarmAsync(model, system, tools, think);
        return true;
    }

    /// <summary>Lets a model that is here read a chat before its question. See <see cref="IEngine.ReadAheadAsync"/>.</summary>
    public async Task<AiReadAhead?> ReadAheadAsync(ModelInfo model, IReadOnlyList<AiChatMessage> messages, AiGenerationOptions options, IReadOnlyList<string>? tools, bool think, CancellationToken stop) =>
        Missing is not null || model.On is not null || model.IsAnywhere || StateOf(model) is not { Complete: true, WhyNot: null } ? null : await engine.ReadAheadAsync(model, messages, options, tools, think, stop);

    /// <param name="think">False: what it thinks is wanted only if it thinks without being asked, as some models of providers do.</param>
    /// <param name="onPlace">Gets the model with its device, when that is found only now, and again when another one has to go on.</param>
    public Task<string> AskAsync(ModelInfo model, IReadOnlyList<AiChatMessage> messages, AiGenerationOptions options, Action<string>? onThought, Action<string> onText, Action<AiChatUsage> onUsage, CancellationToken stop, IReadOnlyList<string>? tools = null, Action<AiToolCall>? onCall = null, Action<ModelInfo>? onPlace = null, bool whole = false, bool think = true, string? keepAs = null) =>
        model.IsAnywhere ? AskAnywhereAsync(model, messages, options, onThought, onText, onUsage, stop, tools, onCall, onPlace) : AskThereAsync(model, messages, options, onThought, onText, onUsage, stop, tools, onCall, false, whole, think, keepAs);

    Task<string> AskThereAsync(ModelInfo model, IReadOnlyList<AiChatMessage> messages, AiGenerationOptions options, Action<string>? onThought, Action<string> onText, Action<AiChatUsage> onUsage, CancellationToken stop, IReadOnlyList<string>? tools, Action<AiToolCall>? onCall, bool goOn, bool whole = false, bool think = true, string? keepAs = null) =>
        model.ProviderId is { } provider ? BrainSpawn.Brain.Providers.AskAsync(providers, provider, model.NameThere, messages, options, tools, onThought, onText, onUsage, onCall, stop, think && onThought is not null)
        : model.On is { } device ? AskOtherAsync(device, model, messages, options, onThought, onText, onUsage, stop, tools, onCall, goOn) : engine.AskAsync(model, messages, options, onThought, onText, usage => { Remember(model, usage); onUsage(usage); }, stop, tools, onCall, goOn, whole, keepAs);

    // ------------------------------------------------------------------ how fast they write here

    List<Measured>? _speeds;

    /// <summary>What was measured on the chip that is used now.</summary>
    IEnumerable<Measured> Speeds => (_speeds ??= ReadSpeeds()).Where(m => m.Chip == (Device ?? ""));

    List<Measured> ReadSpeeds()
    {
        try { return store.Get(SpeedsKey) is { } saved ? JsonSerializer.Deserialize(saved, BrainJson.Default.ListMeasured) ?? [] : []; }
        catch (JsonException ex) { Console.WriteLine($"[models] the measured speeds could not be read: {ex.Message}"); return []; }
    }

    readonly HashSet<int> _heard = [];

    /// <summary>Answers for other programs come from the same chip, so they tell the speed too. Those of this window are remembered when they end.</summary>
    public void Hear(ActivityState? now)
    {
        if (now?.Chip is null || now.Chip != Device && !OnProcessor) return;
        foreach (var one in now.Requests.Reverse()) // the newest come first
            if (one is { From: not Activity.Own, State: "done" or "stopped", Written: >= DeviceWork.EnoughToShow, WriteSpeed: { } speed } && _heard.Add(one.Id)
                && Find(one.Model) is { On: null, IsAnywhere: false } model && !ModelCatalogue.NotForChat.Contains(model)) Remember(model, speed);
    }

    void Remember(ModelInfo model, AiChatUsage usage)
    {
        if (usage is { GeneratedTokens: >= DeviceWork.EnoughToShow, DecodeTokensPerSecond: { } speed }) Remember(model, speed);
    }

    void Remember(ModelInfo model, double speed)
    {
        if (model.Private || !(speed > 0)) return;
        var (all, chip) = (_speeds ??= ReadSpeeds(), Device ?? "");
        var before = all.Find(m => m.Chip == chip && m.Model == model.Name);
        if (before is not null) all.Remove(before);
        var bytes = StateOf(model) is { Complete: true, Bytes: > 0 } here ? here.Bytes : model.Bytes; // the file of another program can be a larger one
        all.Add(new(chip, model.Name, bytes, [.. (before?.Last ?? []).TakeLast(DeviceWork.Recent - 1), Math.Round(speed, 1)]));
        if (all.Count > 50) all.RemoveAt(0); // the one that was not used for longest
        store.Set(SpeedsKey, JsonSerializer.Serialize(all, BrainJson.Default.ListMeasured));
    }

    /// <summary>How fast a chat model writes on this device, as the end of a sentence about it. Null: nobody knows, or it may not fit, and then the size says nothing about the speed.</summary>
    public string? PaceOf(ModelInfo model)
    {
        if (ModelCatalogue.NotForChat.Contains(model)) return null;
        if (Speeds.FirstOrDefault(m => m.Model == model.Name) is { Speed: > 0 } own) return $"wrote {Pace.InWords(own.Speed)} on this device";
        return TooLarge(model) || !Pace.ReadsAll(model.Name + " " + model.File) ? null : PaceOf(model.Bytes);
    }

    /// <summary>The same for a model of which only the size is known.</summary>
    public string? PaceOf(long bytes) => bytes <= 0 || OnProcessor ? null
        : Speeds.Where(m => Memory == 0 || m.Bytes < Memory * 0.8).ToList() is var known && Pace.Of(bytes, known) is { } speed ? $"should write {(Pace.IsFar(bytes, known) ? "" : Pace.InWords(speed) + ", ")}{Pace.BesideReading(speed)}"
        : Memory > 0 ? $"probably writes {Pace.BesideReading(Pace.Guess(bytes, DeviceWork.PowerOf(false, Device ?? "", (long)(Memory / 0.85))))}" : null;

    /// <summary>A browser does not say what chip it has, so before the first answer nothing is known.</summary>
    public bool PaceUnknown => Missing is null && Memory == 0 && Pace.Of(1_000_000_000, Speeds) is null;

    ModelInfo? _place; // of the answer that is being written

    /// <summary>Asks the fastest device. When that one goes away or fails, the next one goes on where its text ends.</summary>
    async Task<string> AskAnywhereAsync(ModelInfo model, IReadOnlyList<AiChatMessage> messages, AiGenerationOptions options, Action<string>? onThought, Action<string> onText, Action<AiChatUsage> onUsage, CancellationToken stop, IReadOnlyList<string>? tools, Action<AiToolCall>? onCall, Action<ModelInfo>? onPlace)
    {
        var (failed, text, called, last) = (new List<string>(), new System.Text.StringBuilder(), false, (Exception?)null);
        if (messages.Any(m => m.Pictures is { Count: > 0 })) // those that would answer without having seen them are no choice
        {
            if (StateOf(model.NameThere) is not { Sees: true }) failed.Add("");
            failed.AddRange(hive.State.Devices.Where(d => !d.Me && !SeesOn(d, model)).Select(d => d.Id));
        }
        while (true)
        {
            _place = null;
            if (await hive.ChooseAsync(model.NameThere, failed, stop) is not { } device)
                throw last ?? new IOException("None of the devices with this model are connected. Open BrainSpawn on one of them, or choose another model.");
            var there = _place = device.Length == 0 ? Ours(model.NameThere) ?? throw new IOException("This device no longer has the model.")
                : OnOthers.FirstOrDefault(m => m.On == device && m.NameThere == model.NameThere) ?? throw new IOException("That model is no longer on the other device.");
            onPlace?.Invoke(there);
            var goOn = text.Length > 0;
            try
            {
                return await AskThereAsync(there, goOn ? [.. messages, new("assistant", text.ToString())] : messages, options, onThought, piece => { text.Append(piece); onText(piece); }, onUsage, stop, tools,
                    onCall is null ? null : call => { called = true; onCall(call); }, goOn);
            }
            catch (Exception ex) when (!stop.IsCancellationRequested && !called)
            {
                Console.WriteLine($"[hive] {there.Title} did not finish: {ex.Message}");
                last = ex;
                failed.Add(device);
            }
        }
    }

    async Task<string> AskOtherAsync(string device, ModelInfo model, IReadOnlyList<AiChatMessage> messages, AiGenerationOptions options, Action<string>? onThought, Action<string> onText, Action<AiChatUsage> onUsage, CancellationToken stop, IReadOnlyList<string>? tools, Action<AiToolCall>? onCall, bool goOn)
    {
        var answer = new OllamaWords.Answer(onThought, onText, onUsage, onCall);
        Exception? wrong = null;
        await hive.AskAsync(device, "POST", "/api/chat", OllamaWords.Question(model.NameThere, messages, options, onThought is not null, tools, goOn), line =>
        {
            try { if (wrong is null) answer.Read(line); }
            catch (Exception ex) { wrong = ex; } // not in the hands of whoever delivers the lines
        }, stop);
        if (wrong is not null) throw wrong;
        return answer.Reason ?? throw new HttpRequestException("The answer was cut off.");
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
        if (!ended) throw new HttpRequestException("The answer was cut off.");
    }

    /// <summary>Tells it whether it may use the tool it has asked for.</summary>
    public Task AllowAsync(Assistant who, ToolAnswer answer, CancellationToken stop) => hive.AskAsync(who.On!, "POST", AssistantDesk.Allow, JsonSerializer.Serialize(answer, DeskJson.Default.ToolAnswer), _ => { }, stop);

    /// <inheritdoc cref="IEngine.HearAsync"/>
    public Task<string> HearAsync(SpawnDev.SpawnJS.JSObjects.Float32Array sound, string language) => engine.HearAsync(sound, language);

    /// <inheritdoc cref="IEngine.HearSentencesAsync"/>
    public Task<List<SaidPart>> HearSentencesAsync(SpawnDev.SpawnJS.JSObjects.Float32Array sound, string language) => engine.HearSentencesAsync(sound, language);

    /// <inheritdoc cref="IEngine.MeaningsAsync"/>
    public Task<List<float[]>> MeaningsAsync(IReadOnlyList<string> texts, CancellationToken stop) => engine.MeaningsAsync(texts, stop);

    /// <inheritdoc cref="IEngine.SpeakAsync"/>
    public Task<SpawnDev.SpawnJS.JSObjects.Float32Array> SpeakAsync(string text, NaturalVoice voice) => engine.SpeakAsync(text, voice);

    /// <inheritdoc cref="IEngine.SaidAtOnce"/>
    public int SaidAtOnce => engine.SaidAtOnce;

    /// <summary>What the engine is doing, in words, while no text has arrived yet. Null when it does not say.</summary>
    public async Task<(string Text, int Percent)?> ProgressAsync(ModelInfo model)
    {
        if (model.IsAnywhere)
        {
            if (_place is null) return ("Looking for the fastest device", -1);
            model = _place;
        }
        if (model.ProviderId is not null) return null;
        if (model.On is { } device)
        {
            if (Place(model) is not { Here: true } place) return ($"Looking for {Place(model)?.Name ?? "the other device"}", -1);
            return (await ProgressThereAsync(device))?.Phase == "load" ? ($"{place.Name} is loading the model", -1) : null;
        }
        return await engine.ProgressAsync() switch
        {
            { Phase: "download", TotalBytes: > 0 } p => ($"Downloading {p.BytesReceived / 1e6:0} of {p.TotalBytes / 1e6:0} MB{Left(p.SecondsRemaining)}", p.Percent),
            { Phase: "download" } => ("Downloading", -1),
            { Phase: "load", ForTokens: > 0 } => ("Making room for a longer chat", -1),
            { Stage: NativeBrain.SavingChat } => ("Saving the other chat", -1),
            { Stage: NativeBrain.OpeningChat } => ("Opening this chat", -1),
            { Phase: "load" } => ("Loading the model", -1),
            _ => null,
        };
    }

    /// <inheritdoc cref="IEngine.ForgetAsync"/>
    public Task ForgetAsync(string chat) => engine.ForgetAsync(chat);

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
        if (!_asked)
            try { await LookAtProvidersAsync(); }
            catch (Exception ex) { Console.WriteLine($"[providers] they are unknown: {ex.Message}"); }
        _states = await engine.OnDeviceAsync();
        var added = _states.Values.Where(s => s.Owner is null).Select(s => s.Other).OfType<ModelInfo>().ToLookup(m => m.Private);
        (Added, _private) = ([.. added[false]], [.. added[true]]);
        var others = _states.Values.Where(s => s is { Owner: not null, Other: not null }).ToLookup(s => s.WhyNot is null, s => s.Other!);
        (FromOthers, Unusable) = ([.. others[true]], [.. others[false]]);
        FindAnywhere();
        // The chosen one may be another program's, which is known only now. If that program has deleted it, the first of ours takes its place until it is back.
        FindChosen();
        Changed?.Invoke();
        if (Downloading) _ = FollowAsync();
        return _states;
    }

    bool _following;

    /// <summary>A download goes on by itself. Whoever has seen one keeps asking until it has ended, whatever page is open: reading aloud and dictation wait for theirs, too.</summary>
    async Task FollowAsync()
    {
        if (_following) return;
        _following = true;
        while (Downloading)
        {
            await Task.Delay(500);
            try { await OnDeviceAsync(); } catch (Exception) { } // the next look may tell
        }
        _following = false;
    }

    void FindChosen()
    {
        if (Find(store.Get(ModelKey)) is { } chosen) _chosen = chosen;
        else if (Find(_chosen.Name) is null) _chosen = ModelCatalogue.Default;
    }

    /// <summary><see cref="DownloadAsync"/> on the device that is looked at.</summary>
    public Task DownloadThereAsync(ModelInfo model) => Shown is { } other ? TellAsync(other, HivePaths.Take, model) : DownloadAsync(model);

    public Task StopDownloadThereAsync(ModelInfo model) => Shown is { } other ? TellAsync(other, HivePaths.StopTaking, model) : StopDownloadAsync(model);

    /// <summary>
    /// Starts the download the user has just asked for, of one of our models or of another one from Hugging Face, on this device. Throws an <see cref="IOException"/> with a sentence
    /// when it cannot.
    /// </summary>
    public async Task DownloadAsync(ModelInfo model)
    {
        if (ModelCatalogue.Known(model.Name) is null) await engine.AddAsync(model);
        if (await ShortOfRoomAsync(model) is { } shortage) { await OnDeviceAsync(); throw new IOException(shortage); }
        Agree(model);
        await engine.DownloadAsync(model);
        _updates.Remove(model.Name); // what comes now is the newest
        await OnDeviceAsync();
    }

    public async Task StopDownloadAsync(ModelInfo model)
    {
        await engine.StopDownloadAsync(model);
        await OnDeviceAsync();
    }

    Dictionary<string, ModelUpdate> _updates = new(StringComparer.OrdinalIgnoreCase);
    DateTime _askedForUpdates;

    /// <summary>What is known about another version of a model on this device. Null: nobody has asked yet, or nobody can say anything.</summary>
    public ModelUpdate? UpdateOf(ModelInfo model) => _updates.GetValueOrDefault(model.Name);

    /// <summary>Asks where the models came from, at most once an hour. Without an answer the page simply says nothing: the models work as before.</summary>
    public async Task LookForUpdatesAsync()
    {
        if (DateTime.UtcNow - _askedForUpdates < TimeSpan.FromHours(1)) return;
        _askedForUpdates = DateTime.UtcNow;
        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(1));
            _updates = (await engine.UpdatesAsync(limit.Token)).ToDictionary(u => u.Name, StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex) { Console.WriteLine($"[models] nobody says whether there are newer versions: {ex.Message}"); _askedForUpdates = DateTime.UtcNow - TimeSpan.FromMinutes(55); } // again in five minutes
        Changed?.Invoke();
    }

    /// <summary>Reads the files of a model once to find out which version they are.</summary>
    public async Task CheckVersionAsync(ModelInfo model)
    {
        if (await engine.CheckStoredAsync(model, CancellationToken.None) is { } told) _updates[model.Name] = told;
        Changed?.Invoke();
    }

    /// <inheritdoc cref="IEngine.TakesChoices"/>
    public bool TakesChoices => engine.TakesChoices;

    /// <inheritdoc cref="IEngine.HasLengthForAll"/>
    public bool HasLengthForAll => engine.HasLengthForAll;

    /// <inheritdoc cref="IEngine.ChooseAsync"/>
    public async Task ChooseForAsync(ModelInfo model, ModelChoice choice)
    {
        await engine.ChooseAsync(model, choice);
        await LookAtModelsAsync();
    }

    /// <summary>Asks the engine anew what is here, and what the loaded ones run with.</summary>
    public async Task LookAtModelsAsync()
    {
        await OnDeviceAsync();
        Changed?.Invoke();
    }

    /// <summary>Removes the downloaded file, and the agreement with it: the next use asks again.</summary>
    public async Task DeleteAsync(ModelInfo model)
    {
        await engine.DeleteAsync(model);
        store.Set(AgreedKey, string.Join('|', (store.Get(AgreedKey) ?? "").Split('|').Where(n => n != model.Name)));
        await OnDeviceAsync();
    }
}
