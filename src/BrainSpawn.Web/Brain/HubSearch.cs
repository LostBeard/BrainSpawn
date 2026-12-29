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
    public enum Wish { Works, Fits, Sees, Thinks, Tools }

    /// <summary>What comes first.</summary>
    public enum Order { Downloads, Trending, Created, Likes, Updated, Small, Large, Name }

    public Order Sort { get; private set; }

    /// <summary>How much memory a model may need, in GB: from, and less than. Null: any.</summary>
    public (int From, int To)? Memory { get; private set; }

    /// <summary>Whose models. Null: anybody's.</summary>
    public string? Maker { get; private set; }

    /// <summary>As <see cref="ModelKinds.FamilyOf"/> calls it. Null: any.</summary>
    public string? Family { get; private set; }

    /// <summary>As Hugging Face files it. Null: any.</summary>
    public string? License { get; private set; }

    /// <summary>In tokens: the least that a chat may be long. 0: any.</summary>
    public int Chat { get; private set; }

    public static readonly IReadOnlyList<(int From, int To)> Memories = [(0, 2), (2, 4), (4, 8), (8, 16), (16, int.MaxValue)];
    public static readonly IReadOnlyList<int> Chats32K = [32_768, 131_072, 262_144];

    /// <summary>Something else than what is there at the start is chosen.</summary>
    public bool Narrowed => Memory is not null || Maker is not null || Family is not null || License is not null || Chat > 0;

    public Task SortBy(Order order)
    {
        Set(() => Sort = order);
        return LookFurtherAsync();
    }

    /// <summary>What was found is looked at, and not the user's own models. It stays when they look at those in between.</summary>
    public bool Shown { get; private set; }

    public void Hide() => Set(() => Shown = false);
    public Task DiscoverAsync()
    {
        if (Searched is null) return BrowseAsync();
        Set(() => Shown = true);
        return Task.CompletedTask;
    }

    public void NeedOnly((int, int)? memory) => Set(() => Memory = memory);
    public void OnlyBy(string? maker) => Set(() => Maker = maker);
    public void OnlyOf(string? family) => Set(() => Family = family);
    public void ChatAtLeast(int tokens) => Set(() => Chat = tokens);
    public void OnlyWith(string? license) => Set(() => License = license);
    public void ShowAll() => Set(() => (Memory, Maker, Family, License, Chat) = (null, null, null, null, 0));

    void Set(Action change)
    {
        change();
        Changed?.Invoke();
    }

    /// <summary>Those who have made what was found, with how many models, the busiest first. The chosen one is always among them.</summary>
    public IReadOnlyList<(string Name, int Count)> Makers => Counted(MakerOf, Maker);
    public IReadOnlyList<(string Name, int Count)> Families => Counted(r => ModelKinds.FamilyOf(r.Architecture), Family);

    public IReadOnlyList<(string Name, int Count)> Licenses => Counted(LicenseOf, License);

    IReadOnlyList<(string, int)> Counted(Func<HubRepo, string> by, string? chosen) => [.. Sieved(maker: by != MakerOf, family: by == MakerOf || by == LicenseOf, license: by != LicenseOf).GroupBy(by).Select(g => (Name: g.Key, Count: g.Count())).OrderByDescending(g => g.Count).ThenBy(g => g.Name, StringComparer.OrdinalIgnoreCase)
        .Select((g, i) => (g, i)).Where(x => x.i < 40 || x.g.Name == chosen).Select(x => x.g)];

    /// <summary>"" when its page names none.</summary>
    static string LicenseOf(HubRepo repo) => repo.License ?? "";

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
        Order.Trending => Sieved().OrderByDescending(r => r.TrendingScore).ThenByDescending(r => r.Downloads),
        Order.Created => Sieved().OrderByDescending(r => r.Created),
        Order.Likes => Sieved().OrderByDescending(r => r.Likes),
        Order.Updated => Sieved().OrderByDescending(r => r.Updated),
        Order.Small => Sieved().OrderBy(r => r.Parameters <= 0).ThenBy(r => r.Parameters), // those that do not say it come last
        Order.Large => Sieved().OrderByDescending(r => r.Parameters),
        Order.Name => Sieved().OrderBy(r => r.Id[(r.Id.IndexOf('/') + 1)..], StringComparer.OrdinalIgnoreCase),
        _ => Sieved().OrderByDescending(r => r.Downloads),
    }];

    /// <summary>With all that is chosen, or without the choice of a maker or a family: so that another one can be chosen.</summary>
    IEnumerable<HubRepo> Sieved(bool maker = true, bool family = true, bool license = true) => Found.Where(r => (!license || License is null || LicenseOf(r) == License) && (!maker || Maker is null || MakerOf(r) == Maker) && (!family || Family is null || ModelKinds.FamilyOf(r.Architecture) == Family) && r.ContextLength >= Chat
        && (Memory is not (var from, var to) || NeedOf(r).Bytes is > 0 and var need && Rounded(need) is var gigabytes && gigabytes >= from && gigabytes < to)
        && Possible.Where(Wishes.Contains).All(w => w switch
    {
        Wish.Works => WorksHere(r) != Works.No,
        Wish.Fits => FitOf(r) is Fitting.Well or Fitting.Tight,
        Wish.Sees => Sees(r),
        Wish.Thinks => r.Thinks,
        _ => r.Tools,
    }));

    /// <summary>As the page writes it: 1.96 GB are "2.0 GB" there.</summary>
    static double Rounded(long bytes) => Math.Round(bytes / 1e9, 1);

    public static Works WorksHere(HubRepo repo) => ModelKinds.Of(repo);

    /// <summary>The part of it that sees is there.</summary>
    public static bool Sees(HubRepo repo) => repo.HasVisionPart;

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
        (Searched, Shown, Busy, Error, Found, LeftOut, Maker, Family, License) = (words, true, true, null, [], 0, null, null, null); // whoever made the last ones may have none of these
        _asked.Clear();
        _asked.Add(HubSort.Downloads);
        Changed?.Invoke();
        try
        {
            var lists = await Task.WhenAll([_hub.SearchAsync(Asked, most, stop),
                .. (more ?? []).Select(kind => _hub.SearchAsync(kind, 50, stop))]);
            var all = lists.Length == 1 ? lists[0] : [.. lists.SelectMany(l => l).DistinctBy(r => r.Id).OrderByDescending(r => r.Downloads)];
            var chat = ForChat(all);
            if (!stop.IsCancellationRequested) (Found, LeftOut) = (chat, all.Count - chat.Count);
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { if (!stop.IsCancellationRequested) Error = InWords(ex); }
        catch (OperationCanceledException) { }
        finally { if (!stop.IsCancellationRequested) { Busy = false; Changed?.Invoke(); } }
        await LookFurtherAsync(); // the order was chosen before this search
    }

    /// <summary>By what Hugging Face was asked to put first, for the words searched for last.</summary>
    readonly HashSet<HubSort> _asked = [];

    /// <summary>What Hugging Face is asked for. "llama3.2:1b" is nowhere there, and "llama3.2 1b" is.</summary>
    string Asked => AtOllama is { Surely: true } its ? its.Name.Replace(':', ' ').Replace('/', ' ') : Searched ?? "";

    static List<HubRepo> ForChat(IEnumerable<HubRepo> repos) => [.. repos.Where(Chats).Select(r => r with { Parameters = ModelKinds.SizeOf(r.Id, r.Parameters) })];

    /// <summary>The newest are not among the most downloaded: for an order that Hugging Face knows, it is asked again, and what it says is added.</summary>
    async Task LookFurtherAsync()
    {
        if (Searched is null || Busy || Error is not null && Found.Count == 0) return;
        HubSort? first = Sort switch { Order.Trending => HubSort.Trending, Order.Created => HubSort.Created, Order.Likes => HubSort.Likes, Order.Updated => HubSort.Updated, _ => null };
        if (Error is not null) Set(() => Error = null);
        if (first is not { } wanted || !_asked.Add(wanted)) return;
        var stop = _stop.Token;
        Set(() => Busy = true);
        try
        {
            var more = await _hub.SearchAsync(Asked, wanted, 100, stop);
            if (stop.IsCancellationRequested) return;
            var known = Found.Select(r => r.Id).ToHashSet();
            var (added, chat) = (more.Where(r => !known.Contains(r.Id)).ToList(), ForChat(more).Where(r => !known.Contains(r.Id)).ToList());
            (Found, LeftOut) = ([.. Found, .. chat], LeftOut + added.Count - chat.Count);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (stop.IsCancellationRequested) return;
            _asked.Remove(wanted);
            Error = InWords(ex);
        }
        finally { if (!stop.IsCancellationRequested) Set(() => Busy = false); }
    }

    readonly Dictionary<string, ModelPage> _pages = [];

    /// <summary>What its page on Hugging Face says about it. Null: it has none that can be read from here.</summary>
    public async Task<ModelPage?> PageOfAsync(HubRepo repo)
    {
        if (_pages.TryGetValue(repo.Id, out var known)) return known;
        try { return _pages[repo.Id] = ModelPage.Read(await http.GetStringAsync($"https://huggingface.co/{repo.Id}/raw/main/README.md")); }
        catch (HttpRequestException ex)
        {
            Console.WriteLine($"[models] the page of {repo.Id} could not be read: {ex.Message}");
            return null;
        }
    }

    public void Close()
    {
        Again();
        (Words, Searched, Shown, Busy, Error, Found, LeftOut) = ("", null, false, false, null, [], 0);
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

    /// <summary>What these files need is known only once <see cref="WeighAsync"/> has looked into them.</summary>
    public static bool IsRough(HubRepo repo, IReadOnlyList<ModelInfo> files) => !ModelKinds.IsMeasured(repo.Architecture) && files.Any(m => m.Least <= 0);

    /// <summary>
    /// The same models with what they really need: the first kilobytes do not tell which parts of a newer kind have to be on the chip. For that the whole header of one file is read, or of a few, which takes some seconds. When
    /// that does not work, they stay as they are.
    /// </summary>
    public async Task<IReadOnlyList<ModelInfo>> WeighAsync(HubRepo repo, IReadOnlyList<ModelInfo> files)
    {
        if (!IsRough(repo, files)) return files;
        if (_weighed.TryGetValue(repo.Id, out var known)) return known;
        try
        {
            return _weighed[repo.Id] = await ModelWeights.OfAsync(files, async one => one.Weighed(await FarHeader.ReadAsync(http, one.Repo, one.File)));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Console.WriteLine($"[models] what the files of {repo.Id} need could not be read: {ex.Message}");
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

    /// <summary>The one to take without thinking: the one on our list, which has been tried. Otherwise of small models the one with 8 bits, which cost little there and answer better, otherwise the usual 4 bits.</summary>
    public ModelInfo? Best(IReadOnlyList<ModelInfo> files)
    {
        ModelInfo? Of(string quantization) => files.FirstOrDefault(m => m.File.Contains(quantization, StringComparison.OrdinalIgnoreCase) && !brain.TooLargeThere(m));
        if (ModelCatalogue.All.Select(ours => files.FirstOrDefault(m => m.Name == ours.Name)).FirstOrDefault(m => m is not null && !brain.TooLargeThere(m)) is { } tried) return tried;
        return Of("Q8_0") is { Bytes: < 1_000_000_000 } small ? small : Of("Q4_K_M");
    }
}
