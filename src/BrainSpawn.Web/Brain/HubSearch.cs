using System.Net;
using BrainSpawn.Brain;
using SpawnDev.AI.Server;
using SpawnDev.ILGPU.ML.GGUF;

namespace BrainSpawn.Web.Brain;

/// <summary>Searches Hugging Face when the user asks for it, and keeps what was found while they look at other pages.</summary>
public sealed class HubSearch(HttpClient http, BrainClient brain)
{
    readonly HuggingFaceModels _hub = new(http);
    CancellationTokenSource _stop = new();

    public event Action? Changed;

    public string Words { get; set; } = "";

    /// <summary>What was searched for last. Empty: the popular ones were asked for. Null: nothing is shown.</summary>
    public string? Searched { get; private set; }
    public bool Busy { get; private set; }
    public string? Error { get; private set; }
    public IReadOnlyList<HubRepo> Found { get; private set; } = [];

    /// <summary>How many more there were that do something else than chat.</summary>
    public int LeftOut { get; private set; }

    /// <summary>What the user wants to see of it. Only what works here, unless they want to see the rest, too.</summary>
    public HashSet<Wish> Wishes { get; } = [Wish.Works];

    /// <summary>"Fits" where the memory is known, and "Small" where it is not, as in a browser.</summary>
    public enum Wish { Works, Fits, Small, Thinks, Tools }

    public const long Small = 2_000_000_000;

    /// <summary>What can be wished for on the device that is looked at.</summary>
    public IEnumerable<Wish> Possible => Enum.GetValues<Wish>().Where(w => w != (brain.MemoryThere == 0 ? Wish.Fits : Wish.Small));

    public void Toggle(Wish wish)
    {
        if (!Wishes.Remove(wish)) Wishes.Add(wish);
        Changed?.Invoke();
    }

    /// <summary>Those of <see cref="Found"/> that are wanted.</summary>
    public IReadOnlyList<HubRepo> Wanted => [.. Found.Where(r => Possible.Where(Wishes.Contains).All(w => w switch
    {
        Wish.Works => WorksHere(r) != Works.No,
        Wish.Fits => FitOf(r) is Fitting.Well or Fitting.Tight,
        Wish.Small => r.Parameters > 0 && ModelKinds.MemoryOf(r.Parameters) < Small,
        Wish.Thinks => r.Thinks,
        _ => r.Tools,
    }))];

    public static Works WorksHere(HubRepo repo) => ModelKinds.Of(repo);

    /// <summary>The names of the files tell it, before anyone opens the list of them.</summary>
    public static bool HasReadable(HubRepo repo) => ModelKinds.HasReadable(repo.Quantizations, repo.Architecture);

    /// <summary>On the device that is looked at.</summary>
    public Fitting FitOf(HubRepo repo) => brain.MostThere is > 0 and var most && ModelKinds.MemoryOf(repo.Parameters) > most ? Fitting.No : ModelKinds.Guess(repo.Parameters, brain.MemoryThere);

    public Task SearchAsync()
    {
        if (!string.IsNullOrWhiteSpace(Words)) return FindAsync(Words.Trim(), 60);
        Close();
        return Task.CompletedTask;
    }

    /// <summary>The most downloaded ones, of all and of each kind that works here, for a user who has no name to search for.</summary>
    public Task BrowseAsync()
    {
        Words = "";
        return FindAsync("", 100, ModelKinds.Popular);
    }

    async Task FindAsync(string words, int most, IReadOnlyList<string>? more = null)
    {
        var stop = Again();
        (Searched, Busy, Error, Found, LeftOut) = (words, true, null, [], 0);
        Changed?.Invoke();
        try
        {
            var lists = await Task.WhenAll([_hub.SearchAsync(words, most, stop), .. (more ?? []).Select(kind => _hub.SearchAsync(kind, 50, stop))]);
            var all = lists.Length == 1 ? lists[0] : [.. lists.SelectMany(l => l).DistinctBy(r => r.Id).OrderByDescending(r => r.Downloads)];
            var chat = all.Where(Chats).Select(r => r with { Parameters = ModelKinds.SizeOf(r.Id, r.Parameters) }).ToList();
            if (!stop.IsCancellationRequested) (Found, LeftOut) = (chat, all.Count - chat.Count);
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { if (!stop.IsCancellationRequested) Error = InWords(ex); }
        catch (OperationCanceledException) { }
        finally { if (!stop.IsCancellationRequested) { Busy = false; Changed?.Invoke(); } }
    }

    public void Close()
    {
        Again();
        (Words, Searched, Busy, Error, Found, LeftOut) = ("", null, false, null, [], 0);
        Changed?.Invoke();
    }

    CancellationToken Again()
    {
        _stop.Cancel();
        return (_stop = new()).Token;
    }

    static string InWords(Exception ex) => ex is HttpRequestException { StatusCode: null } ? "Hugging Face cannot be reached. Is this device online?" : ex.Message;

    /// <summary>Models that turn text into numbers for a search, or paint, are GGUF files too.</summary>
    static bool Chats(HubRepo repo) => repo.Architecture is { } kind && !kind.Contains("bert", StringComparison.OrdinalIgnoreCase)
        && repo.Task is null or "text-generation" or "image-text-to-text" or "any-to-any" or "audio-text-to-text" or "text2text-generation" or "question-answering" or "translation" or "summarization";

    /// <summary>The files of a repository that can be read here, the smallest first, and how many cannot.</summary>
    public async Task<(IReadOnlyList<ModelInfo> Models, int Unreadable)> FilesAsync(HubRepo repo)
    {
        try
        {
            var files = await _hub.FilesAsync(repo.Id);
            var readable = files.Where(f => ModelKinds.IsReadable(f.Quantization, repo.Architecture)).ToList();
            var start = readable.Count == 0 ? null : await StartAsync(readable[0]); // layers and heads are the same in all of them
            return ([.. readable.Select(f => ModelCatalogue.All.FirstOrDefault(m => m.Repo == f.Repo && m.File == f.File) ?? ModelInfo.From(f, start, repo.Thinks, repo.Tools))], files.Count - readable.Count);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException) { throw new IOException(InWords(ex), ex); }
    }

    async Task<GGUFModel?> StartAsync(HubFile file)
    {
        try { return await _hub.StartOfAsync(file.Repo, file.File); }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException) { return null; } // then the cost of a chat stays unknown
    }

    readonly Dictionary<string, string?> _whyNot = [];
    readonly HashSet<string> _refused = [];

    /// <summary>One of its files was looked into, and the engine cannot run it. The others hold the same model.</summary>
    public bool IsRefused(HubRepo repo) => _refused.Contains(repo.Id);

    /// <summary>
    /// Why the engine cannot run a model after all, in words, or null. The list goes by the kind of a model; this reads the start of the file itself, a few megabytes, and is for the moment before gigabytes
    /// are downloaded.
    /// </summary>
    public async Task<string?> WhyNotAsync(ModelInfo model)
    {
        if (_whyNot.TryGetValue(model.Name, out var known)) return known;
        string? why;
        try
        {
            var support = await _hub.SupportAsync(model.Repo, model.File);
            why = support.Runs ? null : $"BrainSpawn cannot run this model yet. What is in the way: {support.Missing[0]}.";
            if (why is not null && _refused.Add(model.Repo)) Changed?.Invoke();
        }
        catch (InvalidDataException) { why = "This file is damaged, or it is not a model."; }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException)
        {
            Console.WriteLine($"[models] {model.Name} could not be checked: {ex.Message} {ex.InnerException?.Message}");
            return null; // the download will say itself what is wrong
        }
        return _whyNot[model.Name] = why;
    }

    /// <summary>The one to take without thinking: of small models the one with 8 bits, which cost little there and answer better, otherwise the usual 4 bits.</summary>
    public ModelInfo? Best(IReadOnlyList<ModelInfo> files)
    {
        ModelInfo? Of(string quantization) => files.FirstOrDefault(m => m.File.Contains(quantization, StringComparison.OrdinalIgnoreCase) && !brain.TooLargeThere(m));
        return Of("Q8_0") is { Bytes: < 1_000_000_000 } small ? small : Of("Q4_K_M");
    }
}
