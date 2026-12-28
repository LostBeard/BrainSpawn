using System.Net;
using System.Text.RegularExpressions;
using BrainSpawn.Brain;
using SpawnDev.AI.Server;
using SpawnDev.ILGPU.ML.GGUF;

namespace BrainSpawn.Web.Brain;

/// <summary>Searches Hugging Face when the user asks for it, and keeps what was found while they look at other pages.</summary>
public sealed partial class HubSearch(HttpClient http, BrainClient brain)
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

    /// <summary>"Fits" only where the memory is known, which it is not in a browser.</summary>
    public enum Wish { Works, Fits, Thinks, Tools }

    /// <summary>What comes first.</summary>
    public enum Order { Downloads, Likes, Updated, Small, Large, Name }

    public Order Sort { get; private set; }

    /// <summary>How much memory a model may need, in GB: from, and less than. Null: any.</summary>
    public (int From, int To)? Memory { get; private set; }

    /// <summary>Whose models. Null: anybody's.</summary>
    public string? Maker { get; private set; }

    /// <summary>As <see cref="ModelKinds.FamilyOf"/> calls it. Null: any.</summary>
    public string? Family { get; private set; }

    /// <summary>In tokens: the least that a chat may be long. 0: any.</summary>
    public int Chat { get; private set; }

    public static readonly IReadOnlyList<(int From, int To)> Memories = [(0, 2), (2, 4), (4, 8), (8, 16), (16, int.MaxValue)];
    public static readonly IReadOnlyList<int> Chats32K = [32_768, 131_072, 262_144];

    /// <summary>Something else than what is there at the start is chosen.</summary>
    public bool Narrowed => Memory is not null || Maker is not null || Family is not null || Chat > 0;

    public void SortBy(Order order) => Set(() => Sort = order);
    public void NeedOnly((int, int)? memory) => Set(() => Memory = memory);
    public void OnlyBy(string? maker) => Set(() => Maker = maker);
    public void OnlyOf(string? family) => Set(() => Family = family);
    public void ChatAtLeast(int tokens) => Set(() => Chat = tokens);
    public void ShowAll() => Set(() => (Memory, Maker, Family, Chat) = (null, null, null, 0));

    void Set(Action change)
    {
        change();
        Changed?.Invoke();
    }

    /// <summary>Those who have made what was found, with how many models, the busiest first. The chosen one is always among them.</summary>
    public IReadOnlyList<(string Name, int Count)> Makers => Counted(MakerOf, Maker);
    public IReadOnlyList<(string Name, int Count)> Families => Counted(r => ModelKinds.FamilyOf(r.Architecture), Family);

    IReadOnlyList<(string, int)> Counted(Func<HubRepo, string> by, string? chosen) => [.. Shown(maker: by != MakerOf, family: by == MakerOf).GroupBy(by).Select(g => (Name: g.Key, Count: g.Count())).OrderByDescending(g => g.Count).ThenBy(g => g.Name, StringComparer.OrdinalIgnoreCase)
        .Select((g, i) => (g, i)).Where(x => x.i < 40 || x.g.Name == chosen).Select(x => x.g)];

    static string MakerOf(HubRepo repo) => repo.Id[..Math.Max(0, repo.Id.IndexOf('/'))];

    /// <summary>What can be wished for on the device that is looked at.</summary>
    public IEnumerable<Wish> Possible => Enum.GetValues<Wish>().Where(w => w != Wish.Fits || brain.MemoryThere > 0);

    public void Toggle(Wish wish)
    {
        if (!Wishes.Remove(wish)) Wishes.Add(wish);
        Changed?.Invoke();
    }

    /// <summary>Those of <see cref="Found"/> that are wanted.</summary>
    public IReadOnlyList<HubRepo> Wanted => [.. Sort switch
    {
        Order.Likes => Shown().OrderByDescending(r => r.Likes),
        Order.Updated => Shown().OrderByDescending(r => r.Updated),
        Order.Small => Shown().OrderBy(r => r.Parameters <= 0).ThenBy(r => r.Parameters), // those that do not say it come last
        Order.Large => Shown().OrderByDescending(r => r.Parameters),
        Order.Name => Shown().OrderBy(r => r.Id[(r.Id.IndexOf('/') + 1)..], StringComparer.OrdinalIgnoreCase),
        _ => Shown().OrderByDescending(r => r.Downloads),
    }];

    /// <summary>With all that is chosen, or without the choice of a maker or a family: so that another one can be chosen.</summary>
    IEnumerable<HubRepo> Shown(bool maker = true, bool family = true) => Found.Where(r => (!maker || Maker is null || MakerOf(r) == Maker) && (!family || Family is null || ModelKinds.FamilyOf(r.Architecture) == Family) && r.ContextLength >= Chat
        && (Memory is not (var from, var to) || NeedOf(r).Bytes is > 0 and var need && Rounded(need) is var gigabytes && gigabytes >= from && gigabytes < to)
        && Possible.Where(Wishes.Contains).All(w => w switch
    {
        Wish.Works => WorksHere(r) != Works.No,
        Wish.Fits => FitOf(r) is Fitting.Well or Fitting.Tight,
        Wish.Thinks => r.Thinks,
        _ => r.Tools,
    }));

    /// <summary>As the page writes it: 1.96 GB are "2.0 GB" there.</summary>
    static double Rounded(long bytes) => Math.Round(bytes / 1e9, 1);

    public static Works WorksHere(HubRepo repo) => ModelKinds.Of(repo);

    /// <summary>The names of the files tell it, before anyone opens the list of them.</summary>
    public static bool HasReadable(HubRepo repo) => ModelKinds.HasReadable(repo.Quantizations, repo.Architecture);

    /// <summary>On the device that is looked at.</summary>
    public Fitting FitOf(HubRepo repo) => ModelKinds.Guess(repo, brain.MemoryThere);

    /// <summary>How fast its usual file writes on this device. Null: nobody knows, or another device is looked at.</summary>
    public string? PaceOf(HubRepo repo) => brain.Shown is not null || WorksHere(repo) == Works.No || FitOf(repo) == Fitting.No || !Pace.ReadsAll(repo.Id + " " + repo.Architecture) ? null : brain.PaceOf(ModelKinds.SizeOf(repo));

    /// <summary>"about 2 GB of memory", or "at least 1.7 GB of memory" where only a smaller file than the usual one fits.</summary>
    public string? NeedsOf(HubRepo repo) => WorksHere(repo) == Works.No ? null : NeedOf(repo).InWords;

    (long Bytes, string? InWords) NeedOf(HubRepo repo)
    {
        if (repo.Parameters <= 0) return default;
        var (usual, least) = ModelKinds.NeedsOf(repo);
        var room = brain.MemoryThere;
        if ((room > 0 ? usual > room : brain.UnknownThere && usual >= 1_950_000_000) && ModelKinds.PartOf(repo) is > 0 and var part && part < usual) return (part, $"at least {ModelInfo.InWords(part)} of graphics memory and a lot of regular memory");
        return room > 0 && usual > room && least <= room ? (least, $"at least {ModelInfo.InWords(least)} of memory") : (usual, $"about {ModelInfo.InWords(usual)} of memory");
    }

    /// <summary>The searched words when they can be a model's name at Ollama, and whether they can hardly be anything else: "llama3.2:1b", "ollama run llama3.2", or the address of its page. Null: they cannot.</summary>
    public (string Name, bool Surely)? AtOllama
    {
        get
        {
            var words = OllamaCommand().Replace(Searched ?? "", "");
            return OllamaRegistry.Split(words) is not (var model, var tag) ? null : (words.Contains(':') || tag != "latest" ? $"{model}:{tag}" : model, words.Contains(':') || words.Contains("ollama.com/") || words != Searched);
        }
    }

    [GeneratedRegex(@"rerank|embedding|(^|[-_.])embed([-_.]|$)", RegexOptions.IgnoreCase)]
    private static partial Regex ForSearches();

    [GeneratedRegex(@"^\s*ollama\s+(run|pull|show)\s+", RegexOptions.IgnoreCase)]
    private static partial Regex OllamaCommand();

    public Task SearchAsync()
    {
        if (!string.IsNullOrWhiteSpace(Words)) return FindAsync(Words.Trim(), 100);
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
        (Searched, Busy, Error, Found, LeftOut, Maker, Family) = (words, true, null, [], 0, null, null); // whoever made the last ones may have none of these
        Changed?.Invoke();
        try
        {
            var lists = await Task.WhenAll([_hub.SearchAsync(AtOllama is { Surely: true } its ? its.Name.Replace(':', ' ').Replace('/', ' ') : words, most, stop), // "llama3.2:1b" is nowhere on Hugging Face, and "llama3.2 1b" is
                .. (more ?? []).Select(kind => _hub.SearchAsync(kind, 50, stop))]);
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

    static string InWords(Exception ex) => ex is HttpRequestException { StatusCode: null } ? "Can't reach Hugging Face. Is this device online?" : ex.Message;

    /// <summary>Models that turn text into numbers for a search, or paint, are GGUF files too. Who makes a file smaller often leaves out what it is for, and some of them have the kind of a chat model: then only the name says it.</summary>
    static bool Chats(HubRepo repo) => repo.Architecture is { } kind && !kind.Contains("bert", StringComparison.OrdinalIgnoreCase) && !ForSearches().IsMatch(repo.Id[(repo.Id.IndexOf('/') + 1)..])
        && repo.Task is null or "text-generation" or "image-text-to-text" or "any-to-any" or "audio-text-to-text" or "text2text-generation" or "question-answering" or "translation" or "summarization";

    /// <summary>The models of a repository that can be read here, the smallest first, and how many cannot. What only helps them is neither.</summary>
    public async Task<(IReadOnlyList<ModelInfo> Models, int Unreadable)> FilesAsync(HubRepo repo)
    {
        try
        {
            var files = (await _hub.FilesAsync(repo.Id)).Where(f => !ModelKinds.IsHelper(f.File)).ToList();
            var readable = files.Where(f => ModelKinds.IsReadable(f.Quantization, repo.Architecture)).ToList();
            var start = readable.Count == 0 ? null : await StartAsync(readable[0]); // layers and heads are the same in all of them
            return ([.. readable.Select(f => ModelCatalogue.All.FirstOrDefault(m => m.Repo == f.Repo && m.File == f.File) ?? ModelInfo.From(f, start, repo.Thinks, repo.Tools) with { OtherFormat = !repo.KnownFormat })], files.Count - readable.Count);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException) { throw new IOException(InWords(ex), ex); }
    }

    readonly Dictionary<string, IReadOnlyList<ModelInfo>> _weighed = [];

    /// <summary>
    /// The same models with what they really need: the first kilobytes do not tell which parts of a newer kind have to be on the chip. For that the whole header of one file is read, which takes a few seconds. When
    /// that does not work, they stay as they are.
    /// </summary>
    public async Task<IReadOnlyList<ModelInfo>> WeighAsync(HubRepo repo, IReadOnlyList<ModelInfo> files)
    {
        var open = files.Where(m => m is { Least: 0, IsFromHub: true }).OrderByDescending(m => m.File.Contains("Q4_K_M", StringComparison.OrdinalIgnoreCase));
        if (ModelKinds.IsMeasured(repo.Architecture) || open.FirstOrDefault() is not { } one) return files;
        if (_weighed.TryGetValue(repo.Id, out var known)) return known;
        if (files.FirstOrDefault(m => m.Least > 0) is { } ours) return [.. files.Select(m => m.Least == 0 ? m.Like(ours) : m)]; // one of them is on our list, with its figures
        try
        {
            var looked = one.Weighed(await FarHeader.ReadAsync(http, one.Repo, one.File));
            return _weighed[repo.Id] = looked.Least == 0 ? files : [.. files.Select(m => m == one ? looked : m.Least == 0 ? m.Like(looked) : m)];
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Console.WriteLine($"[models] what {one.Name} needs could not be read: {ex.Message}");
            return files;
        }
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
            why = ModelKinds.InTheWay(await _hub.SupportAsync(model.Repo, model.File));
            if (why is not null && _refused.Add(model.Repo)) Changed?.Invoke();
        }
        catch (InvalidDataException) { why = ModelKinds.Damaged; }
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
