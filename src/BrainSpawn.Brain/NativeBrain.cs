using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text.Json;
using ILGPU;
using ILGPU.Runtime;
using ILGPU.Runtime.Cuda;
using ILGPU.Runtime.OpenCL;
using SpawnDev.AI;
using SpawnDev.AI.Server;
using SpawnDev.ILGPU;
using SpawnDev.ILGPU.ML;
using SpawnDev.ILGPU.ML.GGUF;
using SpawnDev.ILGPU.ML.Hub;
using SpawnDev.ILGPU.ML.Kernels;

namespace BrainSpawn.Brain;

/// <summary>
/// The engine in a program of its own, not in a browser: the models run on the graphics chip through CUDA or OpenCL, or on the processor. It
/// answers the same Ollama, OpenAI and Anthropic requests as the one in the browser's worker. Nothing touches the chip before the first request.
/// </summary>
[UnsupportedOSPlatform("browser")]
public sealed class NativeBrain : IAsyncDisposable
{
    const long SpareRoom = 1_000_000_000; // a system disk that is filled to the brim breaks more than BrainSpawn
    readonly SemaphoreSlim _starting = new(1, 1);
    readonly HttpClient _http = new() { Timeout = Timeout.InfiniteTimeSpan };
    FileModelStore _store;
    readonly string? _device;
    readonly Lock _choosing = new();
    (string? For, Device Chip)? _chip;
    string _folder;
    readonly Action<string> _log;
    readonly OtherModels _others;
    readonly AddedModels _added;
    readonly RealSizes _sizes;
    readonly OllamaRegistry _ollama;
    readonly JobQueue<ModelInfo> _downloads;
    HttpClientModelSource _source = null!;
    HubModelProvider _provider = null!;
    Accelerator? _accelerator;
    Engine? _engine;
    int _answering;

    /// <summary>Models that had no room with the chat they should get, by name, and how long a chat they get instead. Until the settings change, or the memory is given back.</summary>
    readonly ConcurrentDictionary<string, int> _shorter = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>For tests: whether a chat of this many tokens has room. Null: the chip says.</summary>
    public Func<int, bool>? HasRoom { get; set; }
    volatile string? _learning;

    /// <summary>Models with something they have learned (<see cref="Lesson"/>), and the folder where that is.</summary>
    readonly ConcurrentDictionary<string, (ModelInfo Model, string From, string Folder)> _learned = new(StringComparer.OrdinalIgnoreCase);

    // One for the whole process, never disposed. Looking for devices starts every driver, and on a computer with an older Intel and an older NVIDIA driver (31.0.101.2145
    // and 430.63) the NVIDIA one stops working after the Intel one was started a few times: the next engine would find only the processor.
    static readonly Lazy<Context> Devices = new(() => MLContext.Create().ToContext());

    /// <summary>The chips of this computer. Whoever needs one takes it from here: an NVIDIA driver may not show itself a second time in the same process.</summary>
    public static Context OfThisComputer => Devices.Value;

    sealed record Engine(Device Chip, int LongestChat, ModelResidency Residency, ModelRegistry Registry, AiEmbeddingEngine Embeddings, AiSpeechEngine Ears, AiVoiceEngine Mouth, AiImageEngine Hand, AiVideoEngine Camera, AiMeshEngine Chisel, AiTrainingEngine Teacher, PhotoReader Photos, AiApiRouter Window, AiApiRouter Devices, AiApiRouter Programs) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            Ears.Dispose();
            Mouth.Dispose();
            Hand.Dispose();
            Camera.Dispose();
            Chisel.Dispose();
            Teacher.Dispose();
            Photos.Dispose();
            await Registry.DisposeAsync();
            await Residency.DisposeAsync();
        }
    }

    /// <summary>
    /// Keeps in this folder what the code for a CUDA chip was compiled to, so that the first answer after the next start comes sooner (GeForce 940MX, Qwen3 0.6B: it began
    /// after 0.6 s instead of 2.1). For the whole process, from the next code that is compiled.
    /// </summary>
    public static void KeepCompiled(string folder) => (CudaKernelStore.Directory, CudaKernelStore.Enabled) = (Path.GetFullPath(folder), true);

    /// <summary>The most a model gets to see of a chat, in tokens. 0: what the chip has room for. A change counts from the next request that comes while no other is answered.</summary>
    public int LongestChat { get; set { if (field != value) _shorter.Clear(); field = value; } }

    /// <summary>Where the window's long chats are kept while another one is on the chip, so that they need not be read again: a folder for nothing else. It holds the text of those chats. Null: nowhere.</summary>
    public string? KeptFolder { get; init { field = value; _kept = value is null ? null : new(new FileModelStore(value)) { MaxBytes = RoomForChats(FreeAt(value)) }; } }

    readonly KeptChats? _kept;

    /// <summary>
    /// What all kept chats together may take. One of Qwen 4 35B with 240,000 tokens is about 6 GB (25 KB a token, Data on NV1080, 2027-01-02), and with room for only one of them two such chats would push each
    /// other out every time. So a tenth of what is free, and at least the 8 GB that the library takes by itself; it stops before the disk is full in any case.
    /// </summary>
    public static long RoomForChats(long free) => Math.Clamp(free / 10, 8_000_000_000, 16_000_000_000);

    static long FreeAt(string folder)
    {
        try { return new DriveInfo(Path.GetFullPath(folder)).AvailableFreeSpace; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return 0; } // a folder on the network has no letter
    }

    /// <summary>A chat was deleted, so nothing may be left of it here.</summary>
    public Task ForgetChatAsync(string chat, CancellationToken stop = default) => _kept?.ForgetAsync(chat, stop) ?? Task.CompletedTask;

    /// <summary>The same for all of them.</summary>
    public Task ForgetChatsAsync(CancellationToken stop = default) => _kept?.ForgetAllAsync(stop) ?? Task.CompletedTask;

    readonly ConcurrentDictionary<string, ModelChoice> _choices = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>What the user has chosen for single models, by name. Those that are not in it are automatic.</summary>
    public IReadOnlyDictionary<string, ModelChoice> Choices { get => _choices; init { foreach (var (name, choice) in value) if (choice.Problem() is null) _choices[name] = choice; } }

    /// <summary>Told when a choice has changed, so that it can be kept.</summary>
    public Action? Chosen { get; init; }

    /// <summary>Which of our downloads have another version where they came from. Asks those places; nothing is downloaded. Files of other programs are theirs to update.</summary>
    public async Task<List<ModelUpdate>> UpdatesAsync(CancellationToken stop)
    {
        var here = (await StateAsync()).Models.Where(m => m is { Complete: true, Owner: null, Download: null } && !_learned.ContainsKey(m.Name)).Select(m => m.Name).ToList();
        return here.Count == 0 ? [] : [.. (await _provider.CheckUpdatesAsync(here, stop)).Select(ModelUpdate.From)];
    }

    /// <summary>Reads the files of a model once, to know which version they are. Null: it is not here.</summary>
    public async Task<ModelUpdate?> CheckStoredAsync(string name, CancellationToken stop) =>
        await _provider.CheckStoredAsync(name, _ => Task.CompletedTask, stop) is { } told ? ModelUpdate.From(told) : null;

    /// <summary>Counts from the next request: a model that is in memory is loaded again for it then.</summary>
    public void Choose(string name, ModelChoice choice)
    {
        if (Find(name) is not { } model || ModelCatalogue.NotForChat.Contains(model)) throw new ArgumentException($"There is no chat model called {name}.");
        if (choice.Problem() is { } problem) throw new ArgumentException(problem);
        if (choice == ModelChoice.Automatic) _choices.TryRemove(model.Name, out _);
        else _choices[model.Name] = choice;
        _shorter.TryRemove(model.Name, out _); // it may have room for that
        Chosen?.Invoke();
    }

    ModelChoice ChoiceOf(ModelInfo model) => _choices.GetValueOrDefault(model.Name, ModelChoice.Automatic);

    ModelSettings? SettingsFor(string name) => Find(name) is { } model && ChoiceOf(model) is var choice && choice != ModelChoice.Automatic
        ? new() { KvPrecision = choice.KvBits switch { 32 => KVCachePrecision.F32, 16 => KVCachePrecision.F16, 8 => KVCachePrecision.Q8, _ => null }, ExpertCacheBytes = choice.ExpertBytes > 0 ? choice.ExpertBytes : null, Drafts = choice.Drafts } : null;

    ModelRun? RunOf(string name) => _engine?.Registry.RunInfo(name) is { } run
        ? new(run.ContextLength, run.KvPrecision switch { KVCachePrecision.F32 => 32, KVCachePrecision.Q8 => 8, null => 0, _ => 16 }, run.Drafts, run.ExpertMemoryBytes ?? 0, run.ExpertsStayInFile) : null;

    /// <summary>The chip that runs the models, one of <see cref="Chips"/>. Null, or one that is not there: the best there is. Counts like <see cref="LongestChat"/>.</summary>
    public string? ChosenChip { get; set { if (field != value) _shorter.Clear(); field = value; } }

    /// <summary>What this computer has to run models on, the best first. Looking for it the first time starts every graphics driver.</summary>
    public IReadOnlyList<string> Chips => [.. All().Select(Describe).Distinct()];

    /// <summary>The one that is used, or will be from the next request on.</summary>
    public string ChipInUse => Describe(Chip);

    /// <summary>Its driver was reset. It answers again after the program was started again; until then another chip can be chosen.</summary>
    public bool IsChipLost => _watch.IsLost(ChipInUse);

    readonly ChipWatch _watch = new();

    /// <summary>Whether models that other programs have downloaded are used too, from where they are. Counts at once.</summary>
    public bool UseOthers { get => _others.Wanted; set => _others.Wanted = value; }

    /// <summary>A folder with model files of the user's own. They are used from where they are. Counts at once.</summary>
    public string? OwnFolder { get => _others.Folder; set => _others.Folder = value; }

    /// <summary>How many model files are in it.</summary>
    public int InOwnFolder => _others.InFolder;

    /// <summary>Where downloaded models are kept.</summary>
    public string Folder => _folder;

    /// <summary>While the models are moved to another folder, the share that is done, 0 to 1. Otherwise null.</summary>
    public double? Moving { get; private set; }

    /// <param name="folder">Where downloaded models are kept.</param>
    /// <param name="device">"cuda", "opencl" or "cpu" to use only that; null takes the best there is.</param>
    /// <param name="others">Finds the models of other programs. Null looks where Ollama, LM Studio, Unsloth and Hugging Face's tools keep theirs.</param>
    /// <param name="added">The file that remembers which models the user has added. Null: they are forgotten at the end.</param>
    /// <param name="ollama">Where a model like "llama3.2:1b" comes from. Null: Ollama's registry.</param>
    public NativeBrain(string folder, Action<string> log, string? device = null, Func<IReadOnlyList<LocalModel>>? others = null, string? added = null, OllamaModelSource? ollama = null)
    {
        (_folder, _log, _store, _device) = (Path.GetFullPath(folder), log, new FileModelStore(folder), device);
        _ollama = new(_http) { Source = ollama ?? OllamaModelSource.Registry };
        _others = new(others ?? LocalModels.FindAll, () => _folder, log);
        _added = new(added, log);
        _sizes = new(added is null ? null : Path.Combine(Path.GetDirectoryName(Path.GetFullPath(added))!, "sizes.json"), log);
        foreach (var m in _added.All.Where(ModelCatalogue.IsOurs).ToList()) _added.Remove(m.Name); // it has come onto our own list since
        _downloads = new(m => m.Name, m => m.DownloadOn(BringsDrafts), async (model, report, stop) =>
        {
            var both = await PullAsBothAsync(model, report, stop);
            await _provider.PullAsync(model.Name, p => { both.Take(p.Digest, p.CompletedBytes, p.TotalBytes); return Task.CompletedTask; }, stop);
            ModelsChanged?.Invoke();
        }, log);
        Directory.CreateDirectory(_folder);
        Open();
    }

    static readonly IReadOnlyList<ModelInfo> Offered = [.. ModelCatalogue.All, .. ModelCatalogue.NotForChat];

    static HubModelOption Option(ModelInfo m) => m == ModelCatalogue.ForSearch ? AiEmbeddingEngine.AllMiniLm : m == ModelCatalogue.ForListening ? AiSpeechEngine.WhisperTiny : m == ModelCatalogue.ForSpeaking ? AiVoiceEngine.Kokoro : m == ModelCatalogue.ForOwnVoices ? AiVoiceEngine.ZipVoice : m == ModelCatalogue.ForVideo ? AiVideoEngine.LtxVideo : m == ModelCatalogue.ForObjects ? AiMeshEngine.Trellis2 : ModelCatalogue.Painting(m.Name)?.Download ?? (m.IsFromOllama ? HubModelOption.FromOllama(m.Name, OllamaRegistry.Split(m.Name)!.Value.Model, m.File, m.Bytes, m.About) : new(m.Name, m.Repo, m.File, m.Bytes, m.About)) with { Thinks = m.Thinks, VisionFile = m.Eyes, VisionBytes = m.EyesBytes, DraftFile = m.Drafts, DraftBytes = m.DraftsBytes };

    static HubModelOption Option((ModelInfo Model, string From, string Folder) learned) => Option(learned.Model) with { FilesOf = learned.From };

    /// <summary>Everything that downloads into the folder and knows what is there. It works without the engine.</summary>
    void Open()
    {
        _source = new(_http, _store);
        _provider = new(_source, _http, [.. Offered.Concat(_added.All).Select(Option), .. _learned.Values.Select(Option)])
        {
            BringsDraftModels = _chip is { } known && IsForDrafts(known.Chip), // see Chip
            HuggingFace = new(_http),
            Ollama = _ollama,
            OnFound = found =>
            {
                if (ModelCatalogue.Known(found.Name) is not null) return; // only its part that sees was looked for
                var file = new HubFile(found.Name, found.Repo, found.File, found.ApproxSizeBytes, "", null) { VisionFile = found.VisionFile, VisionBytes = found.VisionBytes, DraftFile = found.DraftFile, DraftBytes = found.DraftBytes };
                _added.Put(_added.Find(found.Name) is { } known ? known.Seeing(file, null) : found.IsOllama ? ModelInfo.FromOllama(new OllamaFile(found.Name, found.OllamaModel!, found.OllamaTag!, "", found.ApproxSizeBytes), null) : ModelInfo.From(file, null));
            },
            OnDeleted = name => // by another program: our own way is DeleteAsync
            {
                if (_added.Find(name) is not null) { _added.Remove(name); _provider.Remove(name); }
                if (_learned.ContainsKey(name)) _ = LearnedGone?.Invoke(name);
            },
            RefusePull = async (model, missing, stop) => new DriveInfo(_folder).AvailableFreeSpace is var free && free < missing + SpareRoom
                ? $"There isn't enough disk space. {model.Name} needs {Gigabytes(missing)} more, {Gigabytes(SpareRoom)} must stay free, and only {Gigabytes(free)} is available."
                : ModelCatalogue.Known(model.Name) is null && missing >= model.ApproxSizeBytes ? await WhyNotAsync(model, stop) : null, // what is here in part was looked at before
        };
    }

    /// <summary>The page looks before it adds a model. Another program that pulls one does not, and would get gigabytes that do not run.</summary>
    async Task<string?> WhyNotAsync(HubModelOption model, CancellationToken stop)
    {
        string? why;
        try
        {
            why = !model.IsOllama ? ModelKinds.InTheWay(await _provider.HuggingFace!.SupportAsync(model.Repo, model.File, stop))
                : await _ollama.FindAsync(model.Name, stop) is { } file ? ModelKinds.WhyNot(await _ollama.HeaderAsync(file, stop), file.SizeBytes) : null;
        }
        catch (InvalidDataException) { why = ModelKinds.Damaged; }
        catch (Exception ex) when (ex is HttpRequestException or IOException or TimeoutException) { return null; } // the download says itself what is wrong
        if (why is null) return null;
        _added.Remove(model.Name);
        _provider.Remove(model.Name);
        return why;
    }

    /// <summary>What a name means in Ollama's registry, and whether that runs here. Null: there is no such model. The name goes to registry.ollama.ai, so only when the user asks for it.</summary>
    public async Task<OllamaFind?> AtOllamaAsync(string name, CancellationToken stop = default)
    {
        if (OllamaRegistry.Split(name) is (var its, var tag) && ModelCatalogue.All.Concat(ModelCatalogue.NotForChat).FirstOrDefault(m => IsSame(m.Name.Contains(':') ? m.Name : m.Name + ":latest", $"{its}:{tag}")) is { } ours) return new(ours, Works.Checked, null); // some of our list have the names they have there
        try
        {
            if (await _ollama.FindAsync(name, stop) is not { } file) return null;
            GGUFModel header;
            try { header = await _ollama.HeaderAsync(file, stop); }
            catch (InvalidDataException) { return new(ModelInfo.FromOllama(file, null), Works.No, ModelKinds.Damaged); }
            var model = ModelInfo.FromOllama(file, header);
            var works = ModelKinds.Of(header.Architecture, header.Tensors.Sum(t => t.Dimensions.Aggregate(1L, (all, d) => all * d)));
            return new(model, works is not Works.No && model.OtherFormat ? Works.Partly : works, ModelKinds.WhyNot(header, file.SizeBytes));
        }
        catch (Exception ex) when (ex is HttpRequestException or TimeoutException) { throw new IOException("Can't reach Ollama. Is this device online?", ex); }
        catch (InvalidDataException ex) { throw new IOException(ex.Message, ex); }
    }

    /// <summary>One of our downloads is complete, or a model was deleted. What other programs do is not seen here.</summary>
    public event Action? ModelsChanged;

    /// <summary>Remembers a model from Hugging Face or Ollama. It is not downloaded yet.</summary>
    public void Add(ModelInfo model)
    {
        if (!model.IsFromHub && !model.IsFromOllama) throw new ArgumentException("This model isn't from Hugging Face or Ollama.");
        if (ModelCatalogue.Known(model.Name) is not null) throw new ArgumentException("This model is already on the list.");
        _added.Put(model);
        _provider.Add(Option(model));
    }

    /// <summary>Downloads one of our models or an added one, after those that were asked for before. <see cref="StateAsync"/> says how far it is.</summary>
    public async Task<bool> DownloadAsync(string name)
    {
        if (Ours(name) is not { } model) return false;
        await _starting.WaitAsync(); // a move looks for downloads and begins under this lock
        try
        {
            if (Moving is not null) throw new IOException("The models are being moved to another folder. Try again when that's finished.");
            _downloads.Start(model);
        }
        finally { _starting.Release(); }
        return true;
    }

    public Task StopDownloadAsync(string name) => _downloads.StopAsync(name);

    /// <summary>A model that was pulled by another program came without its facts, and one from a search only with those of its first kilobytes. All of them are in the file.</summary>
    ModelInfo? Added(string name)
    {
        if (_added.Find(name) is not { LookedInto: false } model || !File.Exists(Path.Combine(_folder, KeyOf(model)))) return _added.Find(name);
        try
        {
            using var file = SpawnDev.ILGPU.ML.GGUF.GGUFSplitStream.Create([.. KeysOf(model).Take(model.IsFromOllama ? 1 : model.Parts.Count).Select(k => (Stream)new FileStream(Path.Combine(_folder, k), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))]);
            var header = SpawnDev.ILGPU.ML.GGUF.GGUFParser.ParseHeader(file);
            model = model.With(header);
            _added.Put(model);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { } // not all of its start is here yet
        return model;
    }

    ModelInfo? Ours(string name) => ModelCatalogue.Known(name) ?? Added(name) ?? (_learned.TryGetValue(name, out var learned) ? learned.Model : null);

    static readonly AcceleratorType[] Best = [AcceleratorType.Cuda, AcceleratorType.OpenCL, AcceleratorType.Velocity];

    /// <summary>Of two chips of a kind, the one with a memory of its own before the one in the processor, then the larger. An NVIDIA chip comes twice: CUDA is the better way to it.</summary>
    static List<Device> All()
    {
        var found = Devices.Value.Devices.Where(d => Best.Contains(d.AcceleratorType)).OrderBy(d => Array.IndexOf(Best, d.AcceleratorType))
            .ThenBy(d => d.Name.Contains("Intel", StringComparison.OrdinalIgnoreCase)).ThenByDescending(d => d.MemorySize).ToList();
        return [.. found.Where(d => d.AcceleratorType != AcceleratorType.OpenCL || !found.Any(other => other.AcceleratorType == AcceleratorType.Cuda && IsSame(other.Name, d.Name)))];
    }

    Device Chip
    {
        get
        {
            lock (_choosing)
            {
                var wanted = ChosenChip;
                if (_chip is { } known && known.For == wanted) return known.Chip;
                var chip = ChooseChip(wanted);
                _chip = (wanted, chip);
                _provider.BringsDraftModels = IsForDrafts(chip);
                return chip;
            }
        }
    }

    /// <summary>Only with CUDA a model writes faster with the small one that guesses ahead (measured by Tuvok and Data on an RTX 4070: Gemma 4 E2B writes code at 298 instead of 171 tokens a second).</summary>
    static bool IsForDrafts(Device chip) => chip.AcceleratorType == AcceleratorType.Cuda;
    bool BringsDrafts => IsForDrafts(Chip);

    Device ChooseChip(string? wanted)
    {
        if (wanted is { Length: > 0 })
        {
            if (All().FirstOrDefault(d => Describe(d) == wanted) is { } chosen) return chosen;
            _log($"{wanted} is not there, so the best of the others is used");
        }
        if (_device is not { Length: > 0 }) return All().FirstOrDefault() ?? throw new InvalidOperationException("This computer doesn't have anything that can run models.");
        AcceleratorType? kind = _device.ToLowerInvariant() switch { "cuda" => AcceleratorType.Cuda, "opencl" => AcceleratorType.OpenCL, "cpu" => AcceleratorType.Velocity, _ => null };
        return Devices.Value.Devices.Where(d => d.AcceleratorType == kind).OrderBy(d => d.Name.Contains("Intel", StringComparison.OrdinalIgnoreCase)).ThenByDescending(d => d.MemorySize).FirstOrDefault()
            ?? throw new InvalidOperationException($"This computer has no {_device} device. It has: {string.Join(", ", Devices.Value.Devices.Select(Describe))}.");
    }

    static string Describe(Device d) => d.AcceleratorType switch
    {
        AcceleratorType.Cuda => $"{d.Name} (CUDA)",
        AcceleratorType.OpenCL => $"{d.Name} (OpenCL)",
        _ => BrainState.Processor,
    };

    /// <summary>The chip, and what is on the disk. Does not start the engine.</summary>
    public async Task<BrainState> StateAsync()
    {
        var (chip, others) = await Task.Run(() => (Chip, _others.All()));
        var files = (await _store.ListAsync()).ToDictionary(f => f.Key);
        var free = new DriveInfo(_folder).AvailableFreeSpace;
        var large = chip.AcceleratorType != AcceleratorType.Velocity && chip.MemorySize >= 3_900_000_000 && GC.GetGCMemoryInfo().TotalAvailableMemoryBytes >= 15_000_000_000;
        var offered = Offered.Where(m => chip.AcceleratorType != AcceleratorType.Velocity || m == ModelCatalogue.ForSearch || !ModelCatalogue.NotForChat.Contains(m)); // without a graphics chip it takes minutes for a sentence
        return new(Describe(chip), large, [.. offered.Concat(_added.All.Select(m => Added(m.Name) ?? m)).Concat(_learned.Values.Select(l => l.Model)).Select(m =>
        {
            var parts = KeysOf(m).Select(k => files.GetValueOrDefault(k)).ToList();
            var here = (SizeBytes: parts.Sum(p => p.SizeBytes), Complete: parts.All(p => p.Complete));
            return !here.Complete && m.Taught is null && others.FirstOrDefault(o => o.WhyNot is null && IsSame(o.File.Name, m.Name)) is { File: { } file } ? State(m, file.SizeBytes, true, true, file.Owner) with { Sees = m.Eyes is not null && file.VisionFiles.Count > 0 }
                : State(m, here.SizeBytes, here.Complete, here.Complete || free >= m.DownloadOn(IsForDrafts(chip)) - here.SizeBytes + SpareRoom) with
                {
                    Sees = here.Complete && EyesOf(m) is { } eyes && files.GetValueOrDefault(eyes).Complete,
                    LacksDrafts = here.Complete && IsForDrafts(chip) && DraftsOf(m) is { } drafts && !files.GetValueOrDefault(drafts).Complete,
                };
        }), .. others.Where(o => !Offered.Concat(_added.All).Any(m => IsSame(o.File.Name, m.Name))).Select(o => State(o.Model, o.File.SizeBytes, o.WhyNot is null, true, o.File.Owner) with { WhyNot = o.WhyNot, Sees = o.Sees })], MemoryFor(chip)) { Ram = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes, Free = free, Drafts = IsForDrafts(chip) };

        ModelState State(ModelInfo m, long bytes, bool complete, bool fits, string? owner = null) =>
            new(m.Name, bytes, complete, fits, (_sizes.With(m, Describe(chip), ModelCatalogue.ShortestChat) ?? m.MemoryWith(ModelCatalogue.ShortestChat)) > MemoryFor(chip), ModelCatalogue.NotForChat.Contains(m) ? 0 : ChatFor(m, chip, LongestChat), owner, ModelCatalogue.Known(m.Name) is null ? m : null, complete && m.Eyes is null ? null : _downloads.Of(m.Name)) { Choice = _choices.GetValueOrDefault(m.Name), Run = complete ? RunOf(m.Name) : null, NoRoomFor = _shorter.ContainsKey(m.Name) ? WishFor(m, chip, LongestChat) : 0 }; // it is listed for a moment longer
    }

    static bool IsSame(string one, string other) => string.Equals(one, other, StringComparison.OrdinalIgnoreCase);

    ModelInfo? Find(string name) => Ours(name) ?? _others.Find(name);

    /// <summary>All about a model of ours, for chat or not.</summary>
    public ModelInfo? Known(string name) => Ours(name);

    /// <summary>What a new model must not be called.</summary>
    public IEnumerable<string> Names => [.. Offered.Concat(_added.All).Select(m => m.Name), .. _others.All().Select(o => o.File.Name), .. _learned.Keys];

    /// <summary>Told when another program has deleted one of the models with something they have learned. They are the <see cref="School"/>'s.</summary>
    internal Func<string, Task>? LearnedGone { get; set; }

    /// <summary>Offers a model with what it has learned beside it, to the window and to other programs.</summary>
    /// <param name="from">The name of the model whose files it needs.</param>
    /// <param name="folder">Where the adapter is.</param>
    internal async Task OfferLearnedAsync(ModelInfo model, string from, string folder)
    {
        await _starting.WaitAsync();
        try
        {
            _provider.Add(Option((model, from, folder))); // the registry wants to know it before it takes what belongs to it
            try { if (_engine is { } engine) await engine.Registry.SetAdapterAsync(model.Name, folder); }
            catch { _provider.Remove(model.Name); throw; }
            _learned[model.Name] = (model, from, folder);
        }
        finally { _starting.Release(); }
        ModelsChanged?.Invoke();
    }

    internal async Task WithdrawLearnedAsync(string name)
    {
        _learned.TryRemove(name, out _);
        try
        {
            if (_engine is { } engine)
            {
                await engine.Registry.EvictAsync(name);
                await engine.Registry.SetAdapterAsync(name, (string?)null);
            }
        }
        finally { _provider.Remove(name); }
        ModelsChanged?.Invoke();
    }

    readonly ConcurrentDictionary<string, bool> _learners = [];

    /// <summary>The models that can learn: ours that are on the disk, and of a kind that the engine can teach. The first time it reads the start of each file.</summary>
    public async Task<List<string>> LearnersAsync()
    {
        var files = (await _store.ListAsync()).Where(f => f.Complete).ToDictionary(f => f.Key);
        var most = Chip.AcceleratorType == AcceleratorType.Velocity ? 10_000_000 : long.MaxValue; // the processor takes days for a model that is of any use
        return await Task.Run(() => ModelCatalogue.All.Concat(_added.All).Where(m => m.Parts.Count == 1 && files.ContainsKey(KeyOf(m)) && m.Bytes <= most && _learners.GetOrAdd(KeyOf(m), key =>
        {
            try
            {
                using var file = File.OpenRead(Path.Combine(_folder, key));
                return AiTrainingEngine.Known.Contains(SpawnDev.ILGPU.ML.GGUF.GGUFParser.ParseHeader(file).Architecture);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { _log($"{key} could not be read: {ex.Message}"); return false; }
        })).Select(m => m.Name).ToList());
    }

    /// <summary>Examples as a model will see them, and what of them it learns.</summary>
    public async Task<IReadOnlyList<AiTrainingPreview>> PreviewAsync(string name, IReadOnlyList<AiTrainingExample> examples, int longest, CancellationToken stop = default)
    {
        if (Ours(name) is not { } model) throw new ArgumentException("This model doesn't exist.");
        await NeedAsync(model, stop);
        await using var file = await _provider.OpenAsync(model.Name, stop);
        return await AiTrainingEngine.PreviewAsync(file, examples, longest, stop);
    }

    /// <summary>
    /// Has a model learn. It waits for the answers that are being written, and until the end the chip does nothing else: whoever asks meanwhile gets a <see cref="BusyException"/>.
    /// </summary>
    /// <exception cref="ArgumentException">There is nothing to learn. The message says why.</exception>
    public async Task<AiTrainedAdapter> TeachAsync(AiTrainingRequest request, CancellationToken stop = default)
    {
        using var both = CancellationTokenSource.CreateLinkedTokenSource(stop, _closed.Token);
        if (Ours(request.Model) is not { } model) throw new ArgumentException("This model doesn't exist.");
        await NeedAsync(model, both.Token);
        _learning = model.Name;
        try
        {
            while (Volatile.Read(ref _answering) > 0) await Task.Delay(50, both.Token);
            AiTrainedAdapter? made = null;
            await UseAsync(async engine =>
            {
                try { made = await engine.Teacher.TrainAsync(request, both.Token); }
                catch (Exception ex) when (IsOutOfMemory(ex))
                {
                    _log($"out of memory: {ex.Message}");
                    throw new InsufficientMemoryException($"{Describe(Chip)} doesn't have enough memory to train {model.Title} with examples this long. Close other programs that use the graphics card, or use shorter examples or a smaller model.", ex);
                }
                return true;
            });
            return made!;
        }
        finally { _learning = null; }
    }

    /// <summary>What is asked for needs the chip, and that is taken.</summary>
    void MakeSureItIsFree()
    {
        if (_learning is { } name) throw new BusyException($"{Find(name)?.Title ?? name} is learning on this device and needs all of its power. Try again when that's done, or stop it on the page \"Train\".");
    }

    /// <summary>Whether the chip had no room left. The engine puts its own words around that, which name the step at which it happened.</summary>
    public static bool IsOutOfMemory(Exception ex) => (ex is CudaException && ex.Message.StartsWith("out of memory", StringComparison.Ordinal))
        || ex is CLException { Error: CLError.CL_OUT_OF_HOST_MEMORY or CLError.CL_MEM_OBJECT_ALLOCATION_FAILURE or CLError.CL_OUT_OF_RESOURCES or CLError.CL_INVALID_BUFFER_SIZE } or OutOfMemoryException
        || (ex is InvalidOperationException && ex.Message.StartsWith("GPU out of memory", StringComparison.Ordinal)) || ex is ModelRoomException || (ex.InnerException is { } cause && IsOutOfMemory(cause));

    /// <summary>What a model may take: the screen and other programs need some of a chip's memory too, and more of the computer's.</summary>
    static long MemoryFor(Device chip) => (long)(chip.AcceleratorType == AcceleratorType.Velocity ? GC.GetGCMemoryInfo().TotalAvailableMemoryBytes * 0.6 : chip.MemorySize * 0.85);

    int ChatFor(ModelInfo model, Device chip, int chosen) => Math.Min(_shorter.GetValueOrDefault(model.Name, int.MaxValue), WishFor(model, chip, chosen));

    int WishFor(ModelInfo model, Device chip, int chosen)
    {
        var own = ChoiceOf(model);
        if (own.Chat > 0) chosen = own.Chat;
        if (own.KvBits == 32) model = model with { CachePerToken = model.CachePerToken * 2 };
        else if (own.KvBits == 8) model = model with { CachePerToken = model.CachePerToken * 17 / 32 }; // 8.5 bits a value: 32 of them share a step
        return chip.AcceleratorType == AcceleratorType.Velocity ? model.ChatOn(chosen, GC.GetGCMemoryInfo().TotalAvailableMemoryBytes, true) : model.ChatOn(chosen, chip.MemorySize, false, grows: model.Outside > 0 && chip.AcceleratorType == AcceleratorType.Cuda);
    }

    string KeyOf(ModelInfo model) => model.IsFromOllama ? HubModelSource.OllamaCacheKey(OllamaRegistry.Split(model.Name)!.Value.Model, model.File, "model") : _source.CacheKey(model.Repo, model.File);
    string? EyesOf(ModelInfo model) => model.Eyes is { } eyes ? _source.CacheKey(model.Repo, eyes) : null;

    string? DraftsOf(ModelInfo model) => model.Drafts is { } drafts ? _source.CacheKey(model.Repo, drafts) : null;

    /// <summary>The model and what belongs to it, counted as one download. Of a model that is here only that is missing.</summary>
    async Task<PullSum> PullAsBothAsync(ModelInfo model, JobReport report, CancellationToken stop)
    {
        var here = await _provider.InstalledAsync(model.Name, stop) is not null;
        return new(report, here, EyesOf(model) is { } eyes && !await _store.ExistsAsync(eyes, stop) ? model.EyesBytes : 0,
            BringsDrafts && DraftsOf(model) is { } drafts && !await _store.ExistsAsync(drafts, stop) ? model.DraftsBytes : 0);
    }

    IEnumerable<string> KeysOf(ModelInfo model) => model.IsFromOllama ? [KeyOf(model)] : model.Files.Select(f => _source.CacheKey(f.Repo, f.File));

    /// <summary>
    /// Writes down what is said, with <see cref="ModelCatalogue.ForListening"/>. That has to be on the disk: only the user may start a download.
    /// </summary>
    /// <param name="samples">One channel, each from -1 to 1.</param>
    /// <param name="rate">Samples per second.</param>
    /// <param name="language">What is spoken, as Whisper's short code.</param>
    public async Task<string> HearAsync(float[] samples, int rate, string language, CancellationToken stop = default) => (await HearAsync(_ => Task.FromResult((samples, rate)), language, false, stop)).Said.Text.Trim();

    /// <summary>The same, and when each sentence was said, in seconds from the beginning of the sound.</summary>
    public async Task<List<SaidPart>> HearSentencesAsync(float[] samples, int rate, string language, CancellationToken stop = default)
    {
        return Sentences(await HearAsync(_ => Task.FromResult((samples, rate)), language, true, stop));
    }

    /// <summary>The same for a sound file of another program, and how many seconds it has.</summary>
    /// <exception cref="ArgumentException">With a sentence: it cannot be read, or there is nothing in it.</exception>
    public async Task<(List<SaidPart> Parts, double Seconds)> HearSentencesAsync(byte[] file, string language, CancellationToken stop = default)
    {
        var heard = await HearAsync(_ => AnySound.ReadAsync(file, _accelerator!, stop), language, true, stop);
        return (Sentences(heard), heard.Seconds);
    }

    static List<SaidPart> Sentences((AiTranscription Said, double Seconds) heard) => SoundPieces.Placed(new(0, heard.Seconds), heard.Said.Text, (heard.Said.Sentences ?? []).Select(s => new SaidPart(s.Start, s.End, s.Text)));

    /// <summary>The same for a sound file of another program (<see cref="AnySound"/>).</summary>
    /// <exception cref="ArgumentException">With a sentence: it cannot be read, or there is nothing in it.</exception>
    public async Task<string> HearAsync(byte[] file, string language, CancellationToken stop = default) => (await HearAsync(_ => AnySound.ReadAsync(file, _accelerator!, stop), language, false, stop)).Said.Text.Trim();

    /// <summary>Speech as a file of one of the <see cref="AnySound.Kinds"/>. The chip makes that, too.</summary>
    public async Task<byte[]> PackAsync(string kind, float[] sound, int rate)
    {
        byte[] file = [];
        await UseAsync(async _ =>
        {
            file = await AnySound.WriteAsync(kind, sound, rate, _accelerator!);
            return true;
        }, chip: true);
        return file;
    }

    /// <summary>What is in a sound file of another program, without having it written down.</summary>
    /// <exception cref="ArgumentException">With a sentence: it cannot be read.</exception>
    public async Task<(float[] Sound, int Rate)> UnpackAsync(byte[] file, CancellationToken stop = default)
    {
        (float[] Sound, int Rate) read = ([], 0);
        await UseAsync(async _ =>
        {
            read = await AnySound.ReadAsync(file, _accelerator!, stop);
            return true;
        }, chip: true);
        return read;
    }

    async Task<(AiTranscription Said, double Seconds)> HearAsync(Func<Engine, Task<(float[] Samples, int Rate)>> read, string language, bool times, CancellationToken stop)
    {
        using var both = CancellationTokenSource.CreateLinkedTokenSource(stop, _closed.Token);
        stop = both.Token;
        await NeedAsync(ModelCatalogue.ForListening, stop);
        (AiTranscription, double) heard = default;
        await UseAsync(engine => InWordsAsync(HearAsync(engine), null, ModelCatalogue.ForListening), chip: true);
        return heard;

        async Task<bool> HearAsync(Engine engine)
        {
            var (samples, rate) = await read(engine);
            if (samples.Length == 0) throw new ArgumentException("This file contains no audio.");
            heard = (await engine.Ears.TranscribeAsync(samples, rate, new AiTranscribeOptions { Language = language, Times = times }, stop), (double)samples.Length / rate);
            return true;
        }
    }

    /// <summary>Turns texts into numbers that are close together when they mean something similar, with <see cref="ModelCatalogue.ForSearch"/>. That has to be on the disk: only the user may start a download.</summary>
    public async Task<List<float[]>> MeaningsAsync(IReadOnlyList<string> texts, CancellationToken stop)
    {
        using var both = CancellationTokenSource.CreateLinkedTokenSource(stop, _closed.Token);
        await NeedAsync(ModelCatalogue.ForSearch, both.Token);
        List<float[]> made = [];
        await UseAsync(engine => InWordsAsync(MakeAsync(engine), null, ModelCatalogue.ForSearch));
        return made;

        async Task<bool> MakeAsync(Engine engine)
        {
            made = [.. (await engine.Embeddings.EmbedAsync(AiEmbeddingEngine.AllMiniLm, texts, ct: both.Token)).Vectors];
            return true;
        }
    }

    async Task NeedAsync(ModelInfo model, CancellationToken stop)
    {
        foreach (var key in KeysOf(model))
            if (!await _store.ExistsAsync(key, stop)) throw new IOException($"{model.Title} isn't on this device yet.");
    }

    /// <summary>Says a text with <see cref="ModelCatalogue.ForSpeaking"/>, which has to be on the disk, part by part (<see cref="NaturalVoice.Parts"/>).</summary>
    /// <param name="onSound">Gets the sound of each part as soon as it is there, <see cref="NaturalVoice.Rate"/> samples for a second.</param>
    public async Task SpeakAsync(string text, NaturalVoice voice, Func<float[], Task> onSound, CancellationToken stop = default)
    {
        using var both = CancellationTokenSource.CreateLinkedTokenSource(stop, _closed.Token);
        stop = both.Token;
        await NeedAsync(ModelCatalogue.ForSpeaking, stop);
        foreach (var part in NaturalVoice.Parts(text, NaturalVoice.ShortPart))
        {
            stop.ThrowIfCancellationRequested();
            float[] sound = [];
            await UseAsync(engine => InWordsAsync(SayAsync(engine), null, ModelCatalogue.ForSpeaking), chip: true);
            await onSound(sound);

            async Task<bool> SayAsync(Engine engine)
            {
                sound = (await engine.Mouth.SpeakWithVoiceAsync(part, voice.Id, ct: stop)).Samples;
                return true;
            }
        }
    }

    /// <summary>
    /// The same with a person's own voice and <see cref="ModelCatalogue.ForOwnVoices"/>, in parts of <see cref="NaturalVoice.LongestPart"/>. The voice is forgotten at the end. If
    /// <see cref="ModelCatalogue.ForListening"/> is on the disk, it hears what was said, and a part with wrong words is said again.
    /// </summary>
    public async Task SpeakAsync(string text, RecordedVoice voice, Func<float[], Task> onSound, CancellationToken stop = default)
    {
        using var kept = new KeptVoice(voice);
        await SpeakAsync(text, kept, onSound, stop);
    }

    /// <summary>A person's voice for more than one text, so that the engine gets to know it only once. It is forgotten at the end.</summary>
    public sealed class KeptVoice(RecordedVoice voice) : IDisposable
    {
        internal RecordedVoice Voice => voice;
        internal string Id { get; } = "own:" + Guid.NewGuid().ToString("N");
        internal Action? Forget { get; set; }
        public void Dispose() => Forget?.Invoke();
    }

    public async Task SpeakAsync(string text, KeptVoice kept, Func<float[], Task> onSound, CancellationToken stop = default)
    {
        var (id, voice) = (kept.Id, kept.Voice);
        using var both = CancellationTokenSource.CreateLinkedTokenSource(stop, _closed.Token);
        stop = both.Token;
        await NeedAsync(ModelCatalogue.ForOwnVoices, stop);
        var listens = true;
        foreach (var key in KeysOf(ModelCatalogue.ForListening)) listens &= await _store.ExistsAsync(key, stop);
        foreach (var part in NaturalVoice.Parts(text))
        {
            stop.ThrowIfCancellationRequested();
            float[] sound = [];
            await UseAsync(engine => InWordsAsync(SayAsync(engine), null, ModelCatalogue.ForOwnVoices), chip: true);
            await onSound(sound);

            async Task<bool> SayAsync(Engine engine)
            {
                kept.Forget = () => engine.Mouth.ForgetVoice(id); // it may be another one than for the part before
                if (!engine.Mouth.HasVoice(id)) await engine.Mouth.PrepareVoiceAsync(id, "", voice.Words, voice.Sound, voice.Rate, stop);
                sound = (await engine.Mouth.SpeakWithVoiceAsync(part, id, transcribe: listens ? async (said, rate) => (await engine.Ears.TranscribeAsync(said, rate, stop, "en")).Text : null, ct: stop)).Samples;
                return true;
            }
        }
    }

    /// <summary>Draws a picture with one of <see cref="ModelCatalogue.Painters"/>, which has to be on the disk. Without a name it takes the best one that is.</summary>
    /// <exception cref="FileNotFoundException">This model doesn't exist.</exception>
    /// <exception cref="ArgumentException">The model cannot draw this. The message says why.</exception>
    public async Task<AiGeneratedImage> DrawAsync(AiImageRequest request, CancellationToken stop = default, Action<bool>? waits = null)
    {
        using var both = CancellationTokenSource.CreateLinkedTokenSource(stop, _closed.Token);
        stop = both.Token;
        var model = request.Model is { } name ? ModelCatalogue.Painters.FirstOrDefault(m => IsSame(m.Name, name)) ?? throw new FileNotFoundException($"The model '{name}' can't create pictures. Use {string.Join(" or ", ModelCatalogue.Painters.Select(m => m.Name))}.")
            : await PainterAsync(request.References.Count, stop) ?? throw new IOException(request.References.Count > 0 ? "This device doesn't have a model that can edit pictures yet." : "This device doesn't have a model that can create pictures yet.");
        await NeedAsync(model, stop);
        AiGeneratedImage? made = null;
        await UseAsync(engine => InWordsAsync(InTurnAsync(true, stop, () => DrawAsync(engine), waits), null, model), chip: true);
        return made!;

        async Task<bool> DrawAsync(Engine engine)
        {
            made = await engine.Hand.GenerateAsync(request with { Model = model.Name }, stop);
            return true;
        }
    }

    /// <summary>Makes a video with <see cref="ModelCatalogue.ForVideo"/>, which has to be on the disk.</summary>
    /// <exception cref="ArgumentException">The model cannot make this. The message says why.</exception>
    public async Task<AiGeneratedVideo> FilmAsync(AiVideoRequest request, CancellationToken stop = default, Action<bool>? waits = null)
    {
        using var both = CancellationTokenSource.CreateLinkedTokenSource(stop, _closed.Token);
        await NeedAsync(ModelCatalogue.ForVideo, both.Token);
        AiGeneratedVideo? made = null;
        await UseAsync(engine => InWordsAsync(InTurnAsync(true, both.Token, () => FilmAsync(engine), waits), null, ModelCatalogue.ForVideo), chip: true);
        return made!;

        async Task<bool> FilmAsync(Engine engine)
        {
            made = await engine.Camera.GenerateAsync(request, both.Token);
            return true;
        }
    }

    /// <summary>Makes a 3D object with <see cref="ModelCatalogue.ForObjects"/>, which has to be on the disk.</summary>
    /// <exception cref="ArgumentException">Nothing can be made of this picture. The message says why.</exception>
    public async Task<AiGeneratedMesh> ShapeAsync(AiMeshRequest request, CancellationToken stop = default, Action<bool>? waits = null)
    {
        using var both = CancellationTokenSource.CreateLinkedTokenSource(stop, _closed.Token);
        await NeedAsync(ModelCatalogue.ForObjects, both.Token);
        AiGeneratedMesh? made = null;
        await UseAsync(engine => InWordsAsync(InTurnAsync(true, both.Token, () => ShapeAsync(engine), waits), null, ModelCatalogue.ForObjects), chip: true);
        return made!;

        async Task<bool> ShapeAsync(Engine engine)
        {
            made = await engine.Chisel.GenerateAsync(request, both.Token);
            return true;
        }
    }

    /// <summary>The best of <see cref="ModelCatalogue.Painters"/> that are on the disk, those that surely fit the chip first. Null: there is none.</summary>
    /// <param name="sources">How many pictures it has to make one from.</param>
    public async Task<ModelInfo?> PainterAsync(int sources = 0, CancellationToken stop = default)
    {
        foreach (var one in ModelCatalogue.Painters.Where(m => ModelCatalogue.Painting(m.Name)!.MaxReferences >= sources).OrderBy(m => m.Needs > MemoryFor(Chip)))
            if ((await Task.WhenAll(KeysOf(one).Select(key => _store.ExistsAsync(key, stop)))).All(there => there)) return one;
        return null;
    }

    /// <summary>
    /// Moves the downloaded models to another folder and keeps them there from now on. Throws an <see cref="IOException"/> with a sentence for the user when that is not
    /// possible; then everything is as it was.
    /// </summary>
    /// <param name="keep">Remembers the folder for the next start. Called when everything has arrived there, before anything is removed here.</param>
    public async Task MoveAsync(string chosen, Action<string> keep, CancellationToken stop = default)
    {
        await _starting.WaitAsync(stop);
        try
        {
            if (Moving is not null) throw new IOException("The models are already being moved.");
            if (_downloads.Busy || Volatile.Read(ref _answering) > 0) throw new IOException("A model is currently answering or being downloaded. Try again when that's done.");
            if (_engine is { } old)
            {
                _engine = null;
                await old.DisposeAsync(); // it holds the files open
            }
            Moving = 0;
        }
        finally { _starting.Release(); }
        try
        {
            var (from, to) = (_folder, ModelsFolder.Prepare(chosen));
            if (string.Equals(from, to, StringComparison.OrdinalIgnoreCase)) return;
            var files = Directory.GetFiles(from);
            await ModelsFolder.CopyAsync(from, to, SpareRoom, share => Moving = share, stop);
            keep(to);
            (_folder, _store) = (to, new FileModelStore(to));
            Open();
            _log($"moved {files.Length} files from {from} to {to}");
            foreach (var file in files)
                try { File.Delete(file); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log($"could not remove {file}: {ex.Message}"); }
        }
        finally { Moving = null; }
    }

    /// <summary>Answers one request of the Ollama, OpenAI or Anthropic protocol from our own window. A model that is not here is downloaded: the window has asked. False when there is no such route.</summary>
    public Task<bool> HandleAsync(string method, string path, JsonElement? body, IAiServerTransport answer) =>
        AnswerAsync(Activity.Own, method, path, body, answer, (engine, a) => engine.Window.TryHandleAsync(method, path, body, a));

    /// <summary>The same for another device of the hive. It uses only what is on the disk. A lent assistant answers with what it has learned, too: the hive's counter sees to it that nobody else does.</summary>
    public Task<bool> HandleDeviceAsync(string from, string method, string path, JsonElement? body, IAiServerTransport answer) =>
        AnswerAsync(from, method, path, body, answer, (engine, a) => engine.Devices.TryHandleAsync(method, path, body, a));

    /// <summary>The same for other programs. As with Ollama, they see and use only what is on the disk, and download a model by asking for that ("pull"). What assistants have learned is not for them.</summary>
    public async Task<bool> HandleProgramAsync(string from, string method, string path, JsonElement? body, IAiServerTransport answer)
    {
        // Programs ask this again and again, only to see whether anyone is there. That is no reason to wake the graphics chip.
        if (method == "GET" && path == "/api/version") { await answer.WriteJsonAsync(200, new { version = OllamaVersion }); return true; }
        if (method is "GET" or "HEAD" && path == "/") { await answer.WriteTextAsync(200, method == "GET" ? "Ollama is running (BrainSpawn)" : ""); return true; } // Ollama's own words, which some look for
        return await AnswerAsync(from, method, path, body, answer, (engine, a) => engine.Programs.TryHandleAsync(method, path, body, a));
    }

    /// <summary>What is asked of the models. Programs also ask for lists, some of them every few seconds, and nobody wants to read about that.</summary>
    static readonly HashSet<string> Worth = ["/api/chat", "/api/generate", "/api/embed", "/api/embeddings", "/api/pull", "/v1/chat/completions", "/v1/completions", "/v1/embeddings", "/v1/messages", "/v1/responses"];

    /// <summary>Loads a model before there is a question. It needs the chip, but it is nothing to read about among the requests.</summary>
    const string Warm = "/api/warm";

    /// <summary>A download does not, and neither does a list.</summary>
    static bool NeedsChip(string method, string path) => method == "POST" && path.Split('?')[0] is var route && (route == Warm || route != "/api/pull" && Worth.Contains(route));

    public Activity Activity { get; } = new();

    readonly ChipTurns _turns = new();

    async Task<bool> InTurnAsync(bool alone, CancellationToken stop, Func<Task<bool>> work, Action<bool>? waits = null)
    {
        using (await _turns.EnterAsync(alone, stop, waits)) return await work();
    }

    /// <summary>A chat waits until a drawing is done. What finds passages is small and quick, and need not.</summary>
    Task<bool> ChatAsync(string method, string path, IAiServerTransport answer, Func<Task<bool>> work) =>
        NeedsChip(method, path) && !path.Contains("/embed", StringComparison.Ordinal) ? InTurnAsync(false, answer.Aborted, work) : work();

    Task<bool> WatchAsync(string from, string method, string path, JsonElement? body, IAiServerTransport answer, Func<IAiServerTransport, Task<bool>> work)
    {
        var route = path.Split('?')[0];
        if (method != "POST" || !Worth.Contains(route)) return work(answer);
        var model = body is { ValueKind: JsonValueKind.Object } request && (request.TryGetProperty("model", out var name) || request.TryGetProperty("name", out name)) && name.ValueKind == JsonValueKind.String ? name.GetString() : null;
        return Activity.WatchAsync(from, route, model, answer, work);
    }

    /// <summary>What is in memory, and the last requests. Asking does not start the engine.</summary>
    public async Task<ActivityState> ActivityAsync()
    {
        await _starting.WaitAsync();
        try
        {
            if (_engine is not { } engine) return new(null, 0, [], Activity.Requests);
            var memory = engine.Chip.AcceleratorType == AcceleratorType.Velocity ? GC.GetGCMemoryInfo().TotalAvailableMemoryBytes : engine.Chip.MemorySize;
            return new(Describe(engine.Chip), memory, [.. engine.Registry.Loaded().Select(m => new LoadedModel(m.Id, m.Bytes, m.ContextLength)), .. engine.Embeddings.Loaded().Select(m => new LoadedModel(m.Model.Name, m.Bytes, 0)),
                .. engine.Ears.IsLoaded ? [new LoadedModel(ModelCatalogue.ForListening.Name, engine.Ears.NeededBytes, 0)] : Array.Empty<LoadedModel>(),
                .. engine.Mouth.IsBuiltInLoaded ? [new LoadedModel(ModelCatalogue.ForSpeaking.Name, AiVoiceEngine.KokoroNeededBytes, 0)] : Array.Empty<LoadedModel>(),
                .. engine.Mouth.IsRecordedLoaded ? [new LoadedModel(ModelCatalogue.ForOwnVoices.Name, AiVoiceEngine.ZipVoiceNeededBytes, 0)] : Array.Empty<LoadedModel>(),
                .. engine.Hand.IsLoaded ? [new LoadedModel(engine.Hand.LoadingModel, engine.Hand.NeededBytes, 0)] : Array.Empty<LoadedModel>(),
                .. engine.Camera.IsLoaded ? [new LoadedModel(ModelCatalogue.ForVideo.Name, engine.Camera.NeededBytes, 0)] : Array.Empty<LoadedModel>(),
                .. engine.Chisel.IsLoaded ? [new LoadedModel(ModelCatalogue.ForObjects.Name, engine.Chisel.NeededBytes, 0)] : Array.Empty<LoadedModel>(),
                .. engine.Teacher.IsLoaded && _learning is { } learning ? [new LoadedModel(learning, engine.Teacher.NeededBytes, 0)] : Array.Empty<LoadedModel>()], Activity.Requests);
        }
        finally { _starting.Release(); }
    }

    /// <summary>For whoever chooses between several devices.</summary>
    public async Task<DeviceWork> WorkAsync()
    {
        var now = await ActivityAsync();
        var power = DeviceWork.PowerOf(Chip.AcceleratorType == AcceleratorType.Velocity, Chip.Name, Chip.MemorySize);
        return new(power, now.Requests.Count(r => r.State == "running") + _turns.Alone * DeviceWork.Drawing + (_learning is null ? 0 : 1000), [.. now.Loaded.Select(m => m.Name)],
            now.Requests.Where(r => r is { Model: not null, WriteSpeed: > 0, Written: >= DeviceWork.Enough }).GroupBy(r => r.Model!).ToDictionary(g => g.Key, g => g.Take(DeviceWork.Recent).Max(r => r.WriteSpeed!.Value))); // the newest come first
    }

    /// <summary>Takes the models out of memory, for a game for example. False while one of them is answering.</summary>
    public async Task<bool> FreeAsync()
    {
        await _starting.WaitAsync(); // no request begins meanwhile
        try
        {
            if (Volatile.Read(ref _answering) > 0) return false;
            _shorter.Clear(); // whatever had no room then may have it now
            if (_engine is not { } engine) return true;
            await engine.Registry.EvictAsync();
            await engine.Embeddings.ReleaseAsync(AiEmbeddingEngine.AllMiniLm);
            await engine.Ears.EvictAsync();
            await engine.Mouth.EvictAsync();
            await engine.Hand.EvictAsync();
            await engine.Camera.EvictAsync();
            await engine.Chisel.EvictAsync();
            return true;
        }
        finally { _starting.Release(); }
    }

    Task<bool> AnswerAsync(string from, string method, string path, JsonElement? body, IAiServerTransport answer, Func<Engine, IAiServerTransport, Task<bool>> ask) => WatchAsync(from, method, path, body, answer, watched =>
        UseAsync(engine => InWordsAsync(WithRoomAsync(engine, body, watched, a => ChatAsync(method, path, a, () => ask(engine, a))), body), NeedsChip(method, path)));

    /// <summary>
    /// Whether a model has room with its chat, only loading it shows. Where it has none, it gets a shorter chat, and the page says so: a model that remembers less is better than one that does not answer.
    /// </summary>
    async Task<bool> WithRoomAsync(Engine engine, JsonElement? body, IAiServerTransport answer, Func<IAiServerTransport, Task<bool>> work)
    {
        for (var one = new OneAnswer(answer); ;)
        {
            string name;
            try { return await work(one); }
            catch (Exception ex) when (IsOutOfMemory(ex) && !IsLost() && Shorten(engine, body) is { } shortened)
            {
                name = shortened;
                _log($"{name} had no room, and gets a chat of {_shorter[name]} tokens: {ex.Message}");
                if (one.Said) throw new InsufficientMemoryException($"{Find(name)?.Title ?? name} ran out of memory. It now gets shorter chats, up to about {ModelInfo.Words(_shorter[name])} words. Please try again.", ex);
            }
            await engine.Registry.EvictAsync(name); // when it was the answer that had no room, the model is still there with the long chat
        }
    }

    /// <summary>The next shorter chat for the model that was asked, and its name. Null: it cannot get a shorter one.</summary>
    string? Shorten(Engine engine, JsonElement? body)
    {
        if (body is not { ValueKind: JsonValueKind.Object } request || !request.TryGetProperty("model", out var asked) || asked.ValueKind != JsonValueKind.String || Find(asked.GetString()!) is not { } model || ModelCatalogue.NotForChat.Contains(model)) return null;
        var now = ChatFor(model, engine.Chip, engine.LongestChat);
        var shorter = ShorterChats.Where(l => l < now).ToList();
        if (shorter.Count == 0) return null;
        // It has failed, so now the estimate may help: loading a large model again and again takes minutes.
        _shorter[model.Name] = shorter.Find(l => model.MemoryWith(l) <= engine.Chip.MemorySize) is > 0 and var likely ? likely : shorter[0];
        return model.Name;
    }

    static readonly IReadOnlyList<int> ShorterChats = [.. ModelCatalogue.ChatLengths.Reverse(), 2048, 1024];

    bool IsLost() => _accelerator is { AcceleratorType: not AcceleratorType.Velocity } chip && _watch.HasLost(Describe(chip.Device), chip.Synchronize);

    /// <summary>
    /// A mistake in the code, ours or a library's: the log says where it is. The page has only its message ("Object reference not set to an instance of an object"), which tells nobody anything.
    /// The stack is names of methods, and nothing of what was asked.
    /// </summary>
    /// <returns>Always false: it is only looked at on its way.</returns>
    bool IsNoted(Exception ex)
    {
        if (ex is NullReferenceException or IndexOutOfRangeException or InvalidCastException or KeyNotFoundException or DivideByZeroException) _log($"a mistake in the code, {ex.GetType().Name}:\n{ex.StackTrace}");
        return false;
    }

    /// <summary>The drivers' word for a model that is too large is no help to anyone.</summary>
    async Task<bool> InWordsAsync(Task<bool> answering, JsonElement? body, ModelInfo? known = null)
    {
        try { return await answering; }
        catch (Exception ex) when (IsNoted(ex)) { throw; }
        catch (Exception ex) when (ex is not (OperationCanceledException or ArgumentException) && IsLost())
        {
            var chip = Describe(_accelerator!.Device);
            _log($"the driver of {chip} was reset: {ex.Message}"); // before the memory: a lost chip has no room for anything either
            throw new ChipLostException(chip, ex);
        }
        catch (Exception ex) when (IsOutOfMemory(ex) && ex is not InsufficientMemoryException)
        {
            _log($"out of memory: {ex.Message}");
            var name = body is { ValueKind: JsonValueKind.Object } request && request.TryGetProperty("model", out var model) ? model.ToString() : known?.Name ?? "The model";
            throw new InsufficientMemoryException($"{Find(name)?.Title ?? name} needs more memory than {Describe(Chip)} has available. Choose a smaller model, close other programs that use the graphics card, or choose shorter chats in the settings.", ex);
        }
    }

    /// <summary>Starts the engine for the first request, and again when the settings have changed and nobody is waiting for an answer of the old one.</summary>
    /// <param name="chip">It cannot be done while a model learns.</param>
    async Task<bool> UseAsync(Func<Engine, Task<bool>> use, bool chip = false)
    {
        Engine engine;
        if (chip) { MakeSureItIsFree(); _watch.Check(ChipInUse); }
        await _starting.WaitAsync();
        try
        {
            ObjectDisposedException.ThrowIf(_closed.IsCancellationRequested, this);
            if (Moving is { } share) throw new IOException($"The models are being moved to another folder ({share:P0} done). Try again when that's finished.");
            if (_engine is { } old && Volatile.Read(ref _answering) == 0 && (old.LongestChat != LongestChat || old.Chip != Chip))
            {
                _engine = null;
                try { await old.DisposeAsync(); }
                catch (Exception ex) when (_watch.IsLost(Describe(old.Chip))) { _log($"what was on the lost chip could not be tidied up: {ex.Message}"); }
            }
            engine = _engine ??= await Task.Run(StartAsync);
            Interlocked.Increment(ref _answering);
        }
        finally { _starting.Release(); }
        try
        {
            if (chip) MakeSureItIsFree(); // a lesson may have begun since; it waits for those that are counted by now
            return await use(engine);
        }
        finally
        {
            NoteSizes(engine);
            Interlocked.Decrement(ref _answering);
        }
    }

    /// <summary>Not of a model whose experts take the memory that happens to be free: that says nothing about what it needs.</summary>
    void NoteSizes(Engine engine)
    {
        foreach (var loaded in engine.Registry.Loaded())
            if (Known(loaded.Id) is { Outside: 0 } model) _sizes.Note(model, Describe(engine.Chip), loaded.Bytes, loaded.ContextLength);
    }

    int Room(int chat) => HasRoom?.Invoke(chat) == false ? throw new InvalidOperationException("GPU out of memory (a test)") : chat;

    async Task<Engine> StartAsync()
    {
        var clock = Stopwatch.StartNew();
        var (chip, longest) = (Chip, LongestChat);
        if (_accelerator is { } other && other.Device != chip) // no engine uses it now
        {
            _accelerator = null;
            try { other.Dispose(); }
            catch (Exception ex) when (_watch.IsLost(Describe(other.Device))) { _log($"the lost chip could not be given back: {ex.Message}"); }
        }
        var accelerator = _accelerator ??= chip.CreateAccelerator(Devices.Value);
        var provider = _provider;
        var progress = new AiProgressTracker(_source);
        provider.OnLoadProgress = (stage, percent) => progress.ReportStage(provider.LoadingModel, stage, percent);
        _others.Provider.OnLoadProgress = (stage, percent) => progress.ReportStage(_others.Provider.LoadingModel, stage, percent); // Qwen 4 from Unsloth's folder takes a minute and a half on a card of 12 GB, and nothing said so
        // Only CUDA says how much is free, and in Windows that is not enough: with a chat model and one that draws on a card of 12 GB, beside a browser, Windows moved memory out of the card. A step of a drawing
        // took minutes then, and nothing could be stopped. With both, the smaller one counts. The limit does not know what a browser or a game holds, and the driver not what it takes next: so a second model
        // is loaded only if a quarter of the card stays free beside it. A model that is alone may have nearly all: Qwen4 35B-A3B with a chat of 262,144 tokens needs 11 of 12 GB.
        var residency = new ModelResidency(accelerator) { Log = _log, BudgetBytes = chip.AcceleratorType == AcceleratorType.Velocity ? MemoryFor(chip) : chip.MemorySize / 100 * 95, ReserveBytes = chip.AcceleratorType == AcceleratorType.Velocity ? 0 : chip.MemorySize / 5 };
        var registry = new ModelRegistry(new CombinedModelProvider(provider, _others.Provider), accelerator, ModelCatalogue.ShortestChat, residency) { ContextLengthFor = name => Find(name) is { } model ? Room(ChatFor(model, chip, longest)) : 0, SettingsFor = SettingsFor };
        // Programs say how long an answer may get, up to what the chat has room for. Those that do not say get a long one, but not an endless one: small models may never stop.
        var engine = new AiChatEngine(registry) { PerfLog = _log, MaxOutputTokens = ModelCatalogue.ChatLengths[^1], DefaultOutputTokens = 4096,
            PassObserver = pass => Activity.Add(pass.Timings, pass.PromptTokensRead, pass.ReusedPrefixTokens, pass.GeneratedTokens, pass.Complete) }; // the numbers, and nothing that was said
        if (_kept is not null)
        {
            _kept.Working = work =>
            {
                if (work.Done) progress.ReportIdle();
                else progress.ReportStage(work.KeepAs, work.Saving ? OllamaWords.SavingChat : OllamaWords.OpeningChat, 0);
            };
            engine.KeptChats = _kept;
        }
        var embeddings = new AiEmbeddingEngine(_source, accelerator, residency, provider.Models);
        var ears = new AiSpeechEngine(_source, _http, accelerator);
        residency.Register("speech", () => ears.IsLoaded, () => ears.NeededBytes, async () => { await ears.EvictAsync(); return !ears.IsLoaded; });
        ears.EvictOtherKind = () => residency.EnsureRoomForAsync("speech");
        var mouth = new AiVoiceEngine(_source, _http, accelerator);
        residency.Register("voice", () => mouth.IsBuiltInLoaded, () => AiVoiceEngine.KokoroNeededBytes, async () => { await mouth.EvictBuiltInAsync(); return !mouth.IsBuiltInLoaded; });
        mouth.EvictOtherKind = () => residency.EnsureRoomForAsync("voice");
        residency.Register("own voice", () => mouth.IsRecordedLoaded, () => AiVoiceEngine.ZipVoiceNeededBytes, async () => { await mouth.EvictRecordedAsync(); return !mouth.IsRecordedLoaded; });
        mouth.MakeRoomForRecorded = () => residency.EnsureRoomForAsync("own voice");
        var hand = new AiImageEngine(_source, _http, accelerator);
        residency.Register("picture", () => hand.IsLoaded, () => hand.NeededBytes, async () => { await hand.EvictAsync(); return !hand.IsLoaded; });
        hand.EvictOtherKind = () => residency.EnsureRoomForAsync("picture", hand.MoreBytes); // a loaded one needs more for a larger picture
        var camera = new AiVideoEngine(_source, accelerator, new VideoFile());
        residency.Register("video", () => camera.IsLoaded, () => camera.NeededBytes, async () => { await camera.EvictAsync(); return true; });
        camera.EvictOtherKind = () => residency.EnsureRoomForAsync("video");
        var chisel = new AiMeshEngine(_source, accelerator);
        residency.Register("object", () => chisel.IsLoaded, () => chisel.NeededBytes, async () => { await chisel.EvictAsync(); return true; });
        chisel.EvictOtherKind = () => residency.EnsureRoomForAsync("object");
        var teacher = new AiTrainingEngine(provider.OpenAsync, accelerator);
        residency.Register("training", () => teacher.IsLoaded, () => teacher.NeededBytes, () => Task.FromResult(!teacher.IsLoaded));
        teacher.EvictOtherKind = () => residency.EnsureRoomForAsync("training");
        foreach (var (model, _, folder) in _learned.Values)
            try { await registry.SetAdapterAsync(model.Name, folder); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { _log($"what {model.Title} has learned could not be read: {ex.Message}"); }
        _log($"the engine runs on {Describe(chip)}, with {Gigabytes(residency.BudgetBytes ?? 0)} for models and {Gigabytes(residency.ReserveBytes)} of it free beside a second one, started in {clock.ElapsedMilliseconds} ms");
        return new(chip, longest, residency, registry, embeddings, ears, mouth, hand, camera, chisel, teacher, new(accelerator),
            Window: new(engine) { Progress = progress, HubModels = provider, Version = OllamaVersion, TakesKeepAs = true }, // only our own window names its chats
            Devices: new(engine) { InstalledModelsOnly = true, Version = OllamaVersion, Embeddings = embeddings },
            Programs: new(engine) { InstalledModelsOnly = true, AllowModelChanges = true, Version = OllamaVersion, Embeddings = embeddings, Offers = name => !(_learned.TryGetValue(name, out var learned) && learned.Model.Private) });
    }

    /// <summary>What /api/version says. Programs made for Ollama compare it with the version that brought a feature they need, so it is the version our routes were checked against.</summary>
    public const string OllamaVersion = "0.40.25";

    static string Gigabytes(long bytes) => FormattableString.Invariant($"{bytes / 1e9:0.0} GB");

    /// <summary>Removes a downloaded model from the chip and from the disk, and an added one from the list. False when it is not ours.</summary>
    public async Task<bool> DeleteAsync(string name)
    {
        if (Ours(name) is not { } model) return false;
        if (Moving is not null) throw new IOException("The models are being moved to another folder. Try again when that's finished.");
        if (_learned.ContainsKey(model.Name))
        {
            if (LearnedGone is { } forget) await forget(model.Name);
            return true;
        }
        if (IsSame(_learning ?? "", model.Name)) throw new IOException($"{model.Title} is currently learning. Stop that first.");
        if (_learned.Values.FirstOrDefault(l => IsSame(l.From, model.Name)).Model is { } needs) throw new IOException($"\"{needs.Title}\" is based on {model.Title} and needs it. Delete that one first.");
        await _downloads.StopAsync(model.Name);
        if (_engine is { } running)
            await (model == ModelCatalogue.ForSearch ? running.Embeddings.ReleaseAsync(AiEmbeddingEngine.AllMiniLm) : model == ModelCatalogue.ForListening ? running.Ears.EvictAsync()
                : model == ModelCatalogue.ForSpeaking ? running.Mouth.EvictBuiltInAsync() : model == ModelCatalogue.ForOwnVoices ? running.Mouth.EvictRecordedAsync() : ModelCatalogue.Painters.Contains(model) ? running.Hand.EvictAsync() : model == ModelCatalogue.ForVideo ? running.Camera.EvictAsync() : model == ModelCatalogue.ForObjects ? running.Chisel.EvictAsync() : running.Registry.EvictAsync());
        foreach (var key in KeysOf(model)) await _store.RemoveAsync(key);
        // Other files of the same model see and guess with the same parts.
        foreach (var of in new[] { EyesOf, DraftsOf })
        {
            if (of(model) is not { } part) continue;
            var there = false;
            foreach (var other in ModelCatalogue.All.Concat(_added.All).Where(m => m.Name != model.Name && of(m) == part)) there |= await _provider.InstalledAsync(other.Name) is not null;
            if (!there) await _store.RemoveAsync(part);
        }
        if (ModelCatalogue.Known(model.Name) is null)
        {
            _added.Remove(model.Name);
            _provider.Remove(model.Name);
        }
        ModelsChanged?.Invoke();
        return true;
    }

    Task? _closing;

    /// <summary>Nothing starts any more after this. Whoever closes it again waits for the same end.</summary>
    public ValueTask DisposeAsync() => new(_closing ??= CloseAsync());

    readonly CancellationTokenSource _closed = new();

    async Task CloseAsync()
    {
        _closed.Cancel();
        await _downloads.StopAllAsync();
        await _starting.WaitAsync();
        (var running, _engine) = (_engine, null);
        _starting.Release(); // whoever waited for it is told that this is closed
        _http.Dispose();
        // The chip's memory must not go while something works with it. A sentence that is being said takes a while on a slow chip; after that nobody waits, and the end of the program takes it all.
        for (var clock = Stopwatch.StartNew(); Volatile.Read(ref _answering) > 0; await Task.Delay(20))
            if (clock.Elapsed.TotalSeconds > 30) { _log("closed while a model was still at work"); return; }
        if (_accelerator is { } chip && _watch.IsLost(Describe(chip.Device))) return; // the end of the program takes it, and a lost chip refuses this too
        if (running is not null) await running.DisposeAsync();
        _accelerator?.Dispose();
    }
}
