using System.Text.Json;
using BrainSpawn.Brain;
using BrainSpawn.Hive;
using BrainSpawn.Web.Device;
using BrainSpawn.Web.Services;
using SpawnDev.AI;
using SpawnDev.AI.Server;
using SpawnDev.ILGPU.ML.Hub;
using SpawnDev.SpawnJS.JSObjects;

namespace BrainSpawn.Web.Brain;

/// <summary>Models on WebGPU, in a worker of this page: one for all tabs where the browser allows that, so the page stays responsive.</summary>
public sealed class WorkerEngine(AiWorkerClient worker, HubModelSource source, DeviceFit device, LocalStore store) : IEngine
{
    const string AddedKey = "brainspawn.models.added", ChoicesKey = "brainspawn.models.choices";
    const long SpareRoom = 100_000_000; // for chats, and because a browser clears everything when it runs out

    JobQueue<ModelInfo>? _downloads;
    string? _saved;
    List<ModelInfo> _added = [];

    JobQueue<ModelInfo> Downloads => _downloads ??= new(m => m.Name, m => m.Download, FetchAsync, line => Console.WriteLine("[models] " + line));

    /// <summary>One of our downloads is complete, or a model was deleted.</summary>
    public event Action? ModelsChanged;

    /// <summary>The models the user has added. Always as they are saved, because another tab may have added one.</summary>
    List<ModelInfo> Added
    {
        get
        {
            var saved = store.Get(AddedKey);
            if (saved == _saved) return _added;
            (_saved, _added) = (saved, []);
            try { if (saved is not null) _added = [.. (JsonSerializer.Deserialize(saved, BrainJson.Default.ListModelInfo) ?? []).Where(m => !ModelCatalogue.IsOurs(m))]; } // some have come onto our own list since
            catch (JsonException ex) { Console.WriteLine($"[models] the list of added models could not be read: {ex.Message}"); }
            return _added;
        }
        set => store.Set(AddedKey, JsonSerializer.Serialize(value, BrainJson.Default.ListModelInfo));
    }

    /// <summary>What was chosen for single models, by name. Always as it is saved, because another tab may have changed it.</summary>
    Dictionary<string, ModelChoice> Choices
    {
        get
        {
            try { if (store.Get(ChoicesKey) is { } saved) return JsonSerializer.Deserialize(saved, WorkerJson.Default.DictionaryStringModelChoice) ?? []; }
            catch (JsonException ex) { Console.WriteLine($"[models] the settings of the models could not be read: {ex.Message}"); }
            return [];
        }
    }

    public bool TakesChoices => true;

    public Task ChooseAsync(ModelInfo model, ModelChoice choice)
    {
        if (choice.Problem() is { } wrong) throw new IOException(wrong);
        var all = Choices;
        if (choice == ModelChoice.Automatic) all.Remove(model.Name); else all[model.Name] = choice;
        store.Set(ChoicesKey, JsonSerializer.Serialize(all, WorkerJson.Default.DictionaryStringModelChoice));
        return Task.CompletedTask;
    }

    /// <summary>Tells the worker how the model is to be loaded. The same again costs nothing, and after a restart it knows nothing any more: so before each question.</summary>
    async Task SettleAsync(ModelInfo model)
    {
        Watch();
        var choice = Choices.GetValueOrDefault(model.Name) ?? ModelChoice.Automatic;
        await AskAsync("POST", "/ai/models/settings", JsonSerializer.Serialize(new HowJson(model.Name, choice.Chat > 0 ? choice.Chat : null, choice.KvBits switch { 32 => "F32", 16 => "F16", 8 => "Q8", _ => null },
            choice.ExpertBytes > 0 ? choice.ExpertBytes : null, choice.Drafts), WorkerJson.Default.HowJson), Check);
        lock (_used) _used.Add(model.Name);
    }

    /// <summary>The models that this page has had loaded. Only of those it asks what they run with: the question alone would start the worker's engine.</summary>
    readonly HashSet<string> _used = [];

    public bool Grows => true;

    /// <summary>The worker knows our own models, and those it was told about.</summary>
    public async Task<IReadOnlyList<ModelUpdate>> UpdatesAsync(CancellationToken stop)
    {
        var files = (await source.Store.ListAsync()).ToDictionary(e => e.Key);
        foreach (var m in Added) if (Here(m, files).Complete) await IntroduceAsync(m);
        return [.. (await worker.GetModelUpdatesAsync(null, stop)).Select(ModelUpdate.From)];
    }

    public async Task<ModelUpdate?> CheckStoredAsync(ModelInfo model, CancellationToken stop)
    {
        await IntroduceAsync(model);
        return await worker.CheckStoredModelAsync(model.Name, null, stop) is { } told ? ModelUpdate.From(told) : null;
    }

    /// <summary>What a loaded model really runs with, and how long its chats can get. Null: it is not in memory, or the worker does not say.</summary>
    async Task<(ModelRun? Run, LengthJson? Length)> RunOfAsync(string name)
    {
        lock (_used) if (!_used.Contains(name)) return default;
        (ModelRun? Run, LengthJson? Length) all = default;
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(3)); // a page is waiting
        try
        {
            await AskAsync("GET", "/ai/models/settings?name=" + Uri.EscapeDataString(name), null, frame =>
            {
                if (frame.T == "error" || frame.Status >= 400 || frame.Data is not { Length: > 0 } data) return;
                var told = JsonSerializer.Deserialize(data, WorkerJson.Default.RunsJson);
                all.Length = told?.Length;
                if (told?.Running is { } now)
                    all.Run = new(now.ContextLength, now.KvPrecision switch { "F32" => 32, "Q8" => 8, null => 0, _ => 16 }, now.Drafts, now.ExpertMemoryBytes ?? 0, false); // in a browser experts always come from the file: no news for anybody
            }, limit.Token);
        }
        catch (Exception ex) when (ex is OperationCanceledException or JsonException or IOException or HttpRequestException) { Console.WriteLine($"[models] what {name} runs with is unknown: {ex.Message}"); }
        return all;
    }

    public async Task<EngineState> LookAsync()
    {
        var fit = await device.LookAsync();
        return new(fit.CanCompute ? null : fit.NoChip ? "This browser supports WebGPU, but can't use it with this device's graphics chip. That's the case on some phones and older computers, and a later version of the browser may change it." : "This browser doesn't support WebGPU, which the models need to run on your graphics card. An up-to-date version of Chrome or Edge works on most computers and Android phones. An iPhone or iPad needs iOS 26 or later.", fit.Large, Unknown: true, Most: fit.Most, Crawls: fit.Crawls);
    }

    public async Task<Dictionary<string, ModelState>> OnDeviceAsync()
    {
        var files = (await source.Store.ListAsync()).ToDictionary(e => e.Key);
        var (states, choices) = (new Dictionary<string, ModelState>(), Choices);
        foreach (var m in ModelCatalogue.All.Concat(ModelCatalogue.NotForChat).Concat(Added))
        {
            var (here, download, added) = (Here(m, files), Downloads.Of(m.Name), ModelCatalogue.Known(m.Name) is null);
            if (here.SizeBytes > 0 || download is not null || added || ModelCatalogue.NotForChat.Contains(m)) 
            {
                var (choice, (run, length)) = (choices.GetValueOrDefault(m.Name), here.Complete ? await RunOfAsync(m.Name) : default);
                var full = length is { Automatic: true, NoRoomForMore: true }; // then it is the device that sets the limit
                states[m.Name] = new(m.Name, here.SizeBytes, here.Complete, Fits: true, Chat: choice is { Chat: > 0 } ? Math.Min(choice.Chat, m.LongestChat) : length?.MayGrowTo ?? run?.Chat ?? 0, Other: added ? m : null, Download: download)
                    { Sees = here.Complete && SeesHere(m, files), Choice = choice, Run = run, NoRoomFor = full ? m.LongestChat : 0, Linked = LinksOf(m, files).Any(), Locked = await LockedAsync(m, files) };
            }
        }
        return states;
    }

    /// <exception cref="Chat.NoFilesException">No model has any room here.</exception>
    public async Task<Shortage?> ShortageAsync(ModelInfo model)
    {
        using (await Chat.SiteFiles.RootAsync()) { }
        var here = Here(model, (await source.Store.ListAsync()).ToDictionary(e => e.Key));
        return here.Complete || await Room.FitsAsync(model.Download - here.SizeBytes + Math.Min(model.Bytes, SpareRoom)) ? null : Shortage.Disk;
    }

    public async Task<string> AskAsync(ModelInfo model, IReadOnlyList<AiChatMessage> messages, AiGenerationOptions options, Action<string>? onThought, Action<string> onText, Action<AiChatUsage> onUsage, CancellationToken stop, IReadOnlyList<string>? tools = null, Action<AiToolCall>? onCall = null, bool goOn = false, bool whole = false, string? keepAs = null)
    {
        // The engine would answer without a file as well, straight from the network. With a full disk nothing would be kept then, and nobody would know.
        if (!Here(model, (await source.Store.ListAsync()).ToDictionary(e => e.Key)).Complete) await FetchAsync(model, delegate { }, stop);
        await OpenUpAsync(model);
        Times.Mark("files listed");
        var answer = new OllamaWords.Answer(onThought, onText, onUsage, onCall);
        Exception? wrong = null;
        await ServeAsync(model, "/api/chat", OllamaWords.Question(model.Name, messages, options, onThought is not null, tools, goOn, whole), frame =>
        {
            try { if (wrong is null && HiveLines.From(frame) is { } line) answer.Read(line); }
            catch (Exception ex) { wrong = ex; } // not in the hands of whoever delivers the frames
        }, stop);
        if (wrong is not null) throw wrong;
        return answer.Reason ?? (stop.IsCancellationRequested ? "stop" : throw new HttpRequestException("The answer was cut off."));
    }

    public async Task WarmAsync(ModelInfo model, string? system, IReadOnlyList<string>? tools, bool think)
    {
        await IntroduceAsync(model);
        using var turn = await Turns.EnterAsync(false, default); // not beside a drawing, which needs the memory for itself
        await SettleAsync(model);
        var (_, failed) = await worker.WarmAsync(["chat"], model.Name, system, tools, think);
        if (failed.Length > 0) throw new IOException(failed[0].Error);
    }

    public async Task<AiReadAhead?> ReadAheadAsync(ModelInfo model, IReadOnlyList<AiChatMessage> messages, AiGenerationOptions options, IReadOnlyList<string>? tools, bool think, CancellationToken stop)
    {
        await IntroduceAsync(model);
        using var turn = await Turns.EnterAsync(false, stop);
        await SettleAsync(model);
        return await worker.ReadAheadAsync(model.Name, messages, options, tools, think, AiLongPrompt.Refuse, stop); // as in a question that is not to be shortened
    }

    /// <summary>What this page and the other devices of the hive have asked.</summary>
    public WorkLog Work { get; } = new();

    /// <summary>Chats and drawings, one after the other.</summary>
    public ChipTurns Turns { get; } = new();

    /// <summary>This page computes or downloads something, for its user or for another device.</summary>
    public bool Busy => Turns.Busy || Downloads.Busy;

    public bool ChipGone => worker.DeviceGone;

    public int Restarts { get; private set; }
    bool _watches;

    void Watch()
    {
        if (_watches) return;
        _watches = true;
        worker.OnWorkerGone += () =>
        {
            Restarts++;
            lock (_used) _used.Clear();
            Console.WriteLine("[engine] the worker is gone; the next question starts a new one");
        };
    }

    /// <summary>
    /// Every request to the worker. What goes wrong with a piece of its answer counts for the whole request: the pieces arrive as messages, and what is thrown there reaches nobody
    /// (a phone without WebGPU, 01-02: the download failed at once, and the page said nothing).
    /// </summary>
    async Task AskAsync(string method, string path, string? body, Action<AiWireFrame> onFrame, CancellationToken stop = default)
    {
        Exception? wrong = null;
        using var end = CancellationTokenSource.CreateLinkedTokenSource(stop);
        try
        {
            await worker.SendAsync(method, path, body, frame =>
            {
                if (wrong is not null) return;
                try { onFrame(frame); }
                catch (Exception ex)
                {
                    wrong = ex;
                    end.Cancel();
                }
            }, end.Token);
        }
        catch when (wrong is not null) { } // it ended because of that
        if (wrong is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(wrong);
    }

    /// <summary>Passes a question to the worker, and the answer back as it comes.</summary>
    public async Task ServeAsync(ModelInfo model, string path, string body, Action<AiWireFrame> onFrame, CancellationToken stop)
    {
        await IntroduceAsync(model);
        using var question = Work.Begin(model.Name);
        using var turn = await Turns.EnterAsync(false, stop);
        var measured = new OllamaWords.Answer(null, _ => { }, usage => { Work.Measured(model.Name, usage); Times.Engine(usage); }, null);
        var began = false;
        Times.Mark("turn");
        await SettleAsync(model);
        await AskAsync("POST", path, body, frame =>
        {
            if (!began) { began = true; Times.Mark("engine began to answer"); }
            if (frame is { T: "event", Data: { } data } && data.Contains("\"eval_duration\"")) measured.Read(data);
            onFrame(frame);
        }, stop);
    }

    /// <summary>The worker knows our own models from its start. Of the added ones it has to be told, and again after it has been restarted.</summary>
    public async Task IntroduceAsync(ModelInfo model)
    {
        if (ModelCatalogue.Known(model.Name) is not null) return;
        await AskAsync("POST", "/ai/models", JsonSerializer.Serialize(new HubModelJson(model.Name, model.Repo, model.File, model.Bytes, model.About, model.Eyes, model.EyesBytes), WorkerJson.Default.HubModelJson), Check);
    }

    static void Check(AiWireFrame frame)
    {
        if (frame.T == "error" || frame.Status >= 400) throw new IOException(Plainly(frame.Data));
    }

    static string? Plainly(string? error)
    {
        var said = EngineErrors.Plainly(error);
        if (said != error) Console.WriteLine("[engine] " + error); // for whoever looks into it
        return said;
    }

    async Task FetchAsync(ModelInfo model, JobReport report, CancellationToken stop)
    {
        await IntroduceAsync(model);
        string? error = null;
        var files = (await source.Store.ListAsync()).ToDictionary(e => e.Key);
        Watch();
        var both = new PullSum(report, Here(model, files).Complete, SeesHere(model, files) ? 0 : model.EyesBytes);
        try { await AskAsync("POST", "/api/pull", JsonSerializer.Serialize(new PullJson(model.Name), WorkerJson.Default.PullJson), frame =>
        {
            if (frame is { T: "error", Name: AiWireFrame.WorkerGone }) throw new AiWorkerGoneException();
            Check(frame);
            if (frame.T != "event" || frame.Data is null) return;
            using var json = JsonDocument.Parse(frame.Data);
            if (json.RootElement.TryGetProperty("error", out var wrong)) error = wrong.GetString();
            else if (json.RootElement.TryGetProperty("completed", out var completed)) both.Take(json.RootElement.TryGetProperty("digest", out var digest) ? digest.GetString() : null, completed.GetInt64(), json.RootElement.TryGetProperty("total", out var total) ? total.GetInt64() : model.Bytes);
        }, stop); }
        catch (AiWorkerGoneException ex) { throw new IOException("The download stopped when this page was left. What is here already is kept.", ex); } // the card has a button that goes on from there
        catch (Exception ex) when (ex is not OperationCanceledException && device.Known is { CanCompute: false })
        {
            Console.WriteLine("[models] " + ex.Message);
            throw new IOException("This model can't be downloaded here. The browser can't use the graphics chip, and the download didn't work without it.", ex);
        }
        if (error is not null) throw new IOException(Plainly(error));
        ModelsChanged?.Invoke();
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
        await LetGoAsync(model);
        try { foreach (var (repo, file) in model.Files) await source.Store.RemoveAsync(source.CacheKey(repo, file)); await CloseEyesAsync(model); }
        catch (IOException ex) when (ex.Message.EndsWith("cannot be deleted now.", StringComparison.Ordinal))
        {
            Console.WriteLine($"[models] {ex.Message}");
            throw new IOException($"{model.Title} is still in use, maybe in another tab. Close the other tabs with BrainSpawn, then try again.", ex);
        }
        if (Added.Any(m => m.Name == model.Name)) Added = [.. Added.Where(m => m.Name != model.Name)];
        ModelsChanged?.Invoke();
    }

    /// <summary>Frees the graphics memory of a chat model, after the answer it is busy with. A model with experts reads them from its files as long as it is loaded, and files in use cannot be deleted.</summary>
    async Task LetGoAsync(ModelInfo model)
    {
        if (ModelCatalogue.NotForChat.Contains(model) || !(await device.LookAsync()).CanCompute) return;
        await IntroduceAsync(model);
        using var turn = await Turns.EnterAsync(false, default);
        await AskAsync("POST", "/api/generate", JsonSerializer.Serialize(new UnloadJson(model.Name, 0), WorkerJson.Default.UnloadJson), Check);
    }

    public async Task<List<SaidPart>> HearSentencesAsync(Float32Array sound, string language)
    {
        var seconds = (double)sound.Length / Chat.Dictation.Rate; // before it is handed over
        var heard = await worker.TranscribeAsync(sound, Chat.Dictation.Rate, new AiTranscribeOptions { Language = language, Times = true });
        return SoundPieces.Placed(new(0, seconds), heard.Text, (heard.Sentences ?? []).Select(s => new SaidPart(s.Start, s.End, s.Text)));
    }

    public async Task<string> HearAsync(Float32Array sound, string language) => (await worker.TranscribeAsync(sound, Chat.Dictation.Rate, language)).Text.Trim();

    public async Task<List<float[]>> MeaningsAsync(IReadOnlyList<string> texts, CancellationToken stop)
    {
        try { return [.. await worker.EmbedAsync(ModelCatalogue.ForSearch.Name, texts, stop)]; }
        catch (AiRequestException ex) when (ex.Code == AiRequestException.NoRoom)
        {
            throw new InsufficientMemoryException($"There isn't enough memory for {ModelCatalogue.ForSearch.Title} beside your chat model. A smaller chat model leaves more room.", ex);
        }
    }

    public async Task<Float32Array> SpeakAsync(string text, NaturalVoice voice) => (await worker.SpeakInVoicePcmJsAsync(text, voice.Id)).Item1;

    /// <summary>Gets the voice of a person ready for <see cref="SpeakLikeAsync"/>.</summary>
    /// <param name="id">What it is to be called until <see cref="ForgetVoiceAsync"/>.</param>
    /// <param name="sound">The recording, <see cref="NaturalVoice.Rate"/> samples for a second. It is handed over.</param>
    /// <param name="words">What is said in it.</param>
    public Task PrepareVoiceAsync(string id, Float32Array sound, string words, CancellationToken stop) => worker.PrepareVoiceAsync(id, "", words, sound, NaturalVoice.Rate, stop);
    public Task ForgetVoiceAsync(string id) => worker.ForgetVoiceAsync(id);

    /// <summary>Says a short text with such a voice.</summary>
    /// <param name="listens"><see cref="ModelCatalogue.ForListening"/>, which has to be here for that, hears what was said, and wrong words are said again.</param>
    public async Task<Float32Array> SpeakLikeAsync(string text, string id, bool listens, CancellationToken stop) => (await worker.SpeakInVoicePcmJsAsync(text, id, listenBack: listens, ct: stop)).Item1;

    /// <summary>Draws a picture with a model that has to be here. It comes as a PNG file, packed by the browser; its pixels stay outside .NET on this side.</summary>
    /// <param name="pictures">The pixels of those it is made from. They are handed over.</param>
    public async Task<(Blob File, int Seed)> DrawAsync(AiImageRequest request, ArrayBuffer? pictures, CancellationToken stop)
    {
        var made = await worker.DrawAsync(request, pictures, stop);
        using var bytes = made.Rgba;
        using var pixels = new Uint8ClampedArray(bytes);
        using var image = new ImageData(pixels, made.Width, made.Height);
        using var canvas = new OffscreenCanvas(made.Width, made.Height);
        using var context = canvas.Get2DContext();
        context.PutImageData(image, 0, 0);
        return (await canvas.ConvertToBlob(), made.Seed); // a PNG, unless one asks for something else
    }

    /// <summary>Makes a video with a model that has to be here. Its file stays outside .NET.</summary>
    /// <param name="pictures">The pixels of those it begins and ends with. They are handed over.</param>
    public async Task<(ArrayBuffer File, int Seed)> FilmAsync(AiVideoRequest request, ArrayBuffer? pictures, CancellationToken stop)
    {
        var made = await worker.MakeVideoAsync(request, pictures, stop);
        return (made.File.Outside!, made.Seed);
    }

    /// <summary>Makes a 3D object with a model that has to be here. Its file stays outside .NET.</summary>
    /// <param name="picture">The pixels of what it is made from. They are handed over.</param>
    public async Task<(ArrayBuffer File, int Seed)> ShapeAsync(AiMeshRequest request, ArrayBuffer picture, CancellationToken stop)
    {
        var made = await worker.MakeMeshAsync(request, picture, stop);
        return (made.Glb, made.Seed);
    }

    // ------------------------------------------------------------------ files of the user (LocalFiles)

    IEnumerable<string> LinksOf(ModelInfo model, Dictionary<string, ModelStoreEntry> files) =>
        model.Files.Append((model.Repo, model.Eyes ?? model.File)).Select(f => source.CacheKey(f.Item1, f.Item2)).Distinct().Where(key => files.GetValueOrDefault(key).LinkedFile is not null);

    async Task<string?> LockedAsync(ModelInfo model, Dictionary<string, ModelStoreEntry> files)
    {
        foreach (var key in LinksOf(model, files))
            if (await source.Cache.CheckLinkAsync(key) is { } fault) return InWords(fault);
        return null;
    }

    static string InWords(ModelLinkFault fault) => fault switch
    {
        ModelLinkFault.PermissionNeeded => "Your browser asks you again before BrainSpawn can read this file.",
        ModelLinkFault.Changed => "This file has changed since you chose it. Choose it again to use it.",
        _ => "This file isn't where it was. Choose it again to use it.",
    };

    /// <summary>After a restart the browser wants to ask the user again, and may do so only right after a click or a key: so at the beginning of a question.</summary>
    async Task OpenUpAsync(ModelInfo model)
    {
        foreach (var key in LinksOf(model, (await source.Store.ListAsync()).ToDictionary(e => e.Key)).ToList())
        {
            if (await source.Cache.CheckLinkAsync(key) is not { } fault) continue;
            var may = false;
            if (fault == ModelLinkFault.PermissionNeeded)
                try { may = await source.Cache.RequestLinkPermissionAsync(key); }
                catch (Exception ex) { Console.WriteLine($"[models] the browser did not ask: {ex.Message}"); }
            if (!may) throw new IOException(fault == ModelLinkFault.PermissionNeeded ? "BrainSpawn needs your permission to read this model's file. Try again, and choose Allow when your browser asks." : InWords(fault));
            ModelsChanged?.Invoke();
        }
    }

    bool SeesHere(ModelInfo model, Dictionary<string, ModelStoreEntry> files) => model.Eyes is { } eyes && files.GetValueOrDefault(source.CacheKey(model.Repo, eyes)).Complete;

    /// <summary>Removes the part that sees, unless another file of the same model is here and sees with it.</summary>
    async Task CloseEyesAsync(ModelInfo model)
    {
        if (model.Eyes is not { } eyes) return;
        var files = (await source.Store.ListAsync()).ToDictionary(e => e.Key);
        if (!ModelCatalogue.All.Concat(Added).Any(m => m.Name != model.Name && m.Repo == model.Repo && m.Eyes == eyes && Here(m, files).Complete)) await source.Store.RemoveAsync(source.CacheKey(model.Repo, eyes));
    }

    (long SizeBytes, bool Complete) Here(ModelInfo model, Dictionary<string, ModelStoreEntry> files)
    {
        var parts = model.Files.Select(f => files.GetValueOrDefault(source.CacheKey(f.Repo, f.File))).ToList();
        return (parts.Sum(p => p.SizeBytes), parts.All(p => p.Complete));
    }
}

sealed record HubModelJson(string Name, string Repo, string File, long SizeBytes, string Description, string? VisionFile, long VisionBytes);
sealed record PullJson(string Model);
sealed record HowJson(string Name, int? ContextLength, string? KvPrecision, long? ExpertCacheBytes, bool? Drafts);
sealed record RunsJson(RunningJson? Running, LengthJson? Length);
sealed record LengthJson(bool Automatic, int Tokens, int? MayGrowTo, bool NoRoomForMore);
sealed record RunningJson(int ContextLength, string? KvPrecision, bool Drafts, long? ExpertMemoryBytes);
sealed record UnloadJson(string Model, [property: System.Text.Json.Serialization.JsonPropertyName("keep_alive")] int KeepAlive);

[System.Text.Json.Serialization.JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[System.Text.Json.Serialization.JsonSerializable(typeof(HubModelJson))]
[System.Text.Json.Serialization.JsonSerializable(typeof(PullJson))]
[System.Text.Json.Serialization.JsonSerializable(typeof(HowJson))]
[System.Text.Json.Serialization.JsonSerializable(typeof(RunsJson))]
[System.Text.Json.Serialization.JsonSerializable(typeof(Dictionary<string, ModelChoice>))]
[System.Text.Json.Serialization.JsonSerializable(typeof(UnloadJson))]
sealed partial class WorkerJson : System.Text.Json.Serialization.JsonSerializerContext;
