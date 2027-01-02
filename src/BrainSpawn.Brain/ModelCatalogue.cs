using System.Text.RegularExpressions;
using SpawnDev.AI.Server;
using SpawnDev.ILGPU.ML;
using SpawnDev.ILGPU.ML.GGUF;

namespace BrainSpawn.Brain;

/// <summary>A model BrainSpawn offers.</summary>
/// <param name="Bytes">The exact size of what it downloads.</param>
/// <param name="MoreFiles">Of the same repository, for a model that is more than one file.</param>
/// <param name="CachePerToken">What it keeps in memory of each token of a chat, in bytes: layers x key/value heads x (key + value length) x 2, from the file's header. On a desktop: in a browser the engine needs one or two thousand bytes more for each token of the newer kinds.</param>
/// <param name="LongestChat">In tokens, about three quarters of a word each: the longest chat it was made for, its answer included.</param>
/// <param name="LongestAnswer">In tokens.</param>
/// <param name="Thinks">It can reason before it answers, when asked to.</param>
/// <param name="KnowsTools">It was trained to call tools. Others only imitate the look of a call.</param>
public sealed partial record ModelInfo(string Name, string Title, string About, long Bytes, string Repo, string File, int CachePerToken, int LongestChat = 40960, int LongestAnswer = 2048, bool Thinks = false, bool KnowsTools = false, IReadOnlyList<string>? MoreFiles = null)
{
    [System.Text.Json.Serialization.JsonIgnore] public IEnumerable<(string Repo, string File)> Files => [.. Parts.Select(file => (Repo, file)), .. (MoreFiles ?? []).Select(file => (Repo, file)), .. FilesElsewhere];

    /// <summary>The files that the model itself is in, <see cref="File"/> first. Large ones are cut into several (name-00001-of-00003.gguf), and the engine reads them as one.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public IReadOnlyList<string> Parts => GGUFSplitStream.PartNames(File);

    /// <summary>Files of other repositories that belong to it.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public IReadOnlyList<(string Repo, string File)> FilesElsewhere { get; init; } = [];

    /// <summary>The id of the <see cref="Lesson"/> in which it was made of another model, with the files of that. Null: it is as it was downloaded.</summary>
    public string? Taught { get; init; }

    /// <summary>It has learned from what an assistant was told and said, and could repeat some of it. So it is there for that assistant, and other programs do not get it.</summary>
    public bool Private { get; init; }

    const string AnyDevice = "*";

    /// <summary>The device of the hive that has it, by its id. Null: this one.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public string? On { get; init; }

    /// <summary>What it is called there.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public string NameThere => On is null ? Name : Name[..Name.LastIndexOf('@')];

    /// <summary>The same model on another device. Both may have it, so it needs a name of its own.</summary>
    public ModelInfo At(string device, string deviceName) => this with { On = device, Name = NameAt(Name, device), Title = $"{Title} on {deviceName}" };

    /// <param name="device">Null: this one.</param>
    public static string NameAt(string model, string? device) => device is null ? model : $"{model}@{device[..8]}";

    /// <summary>The same model, wherever in the hive the answer is there soonest.</summary>
    public ModelInfo AtAny() => this with { On = AnyDevice, Name = $"{NameThere}@{AnyDevice}", Title = $"{ModelCatalogue.Find(NameThere)?.Title ?? Title}, fastest device" };

    [System.Text.Json.Serialization.JsonIgnore] public bool IsAnywhere => On == AnyDevice;

    const string AtProvider = "provider:";

    /// <summary>The provider that runs it (<see cref="Provider"/>), by its id. Null: it runs here or on a device of the hive.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public string? ProviderId => On?.StartsWith(AtProvider, StringComparison.Ordinal) == true ? On[AtProvider.Length..] : null;

    /// <summary>What nobody has said is taken to be possible. If it is not, the provider says so.</summary>
    public static ModelInfo Online(Provider provider, ProviderModel model)
    {
        var chat = model.Chat > 0 ? model.Chat : 32768;
        var about = string.Join(". ", new[] { model.Title is null ? null : model.Name, model.Chat > 0 ? $"Reads about {Words(model.Chat)} words at once" : null, model.Sees == true ? "Understands pictures" : null }.Where(s => s is not null));
        return new ModelInfo($"{model.Name}@{AtProvider}{provider.Id}", $"{model.Title ?? model.Name} at {provider.Name}", about, 0, "", "", 0, chat, Math.Min(8192, chat / 4), Thinks: model.Thinks ?? true, KnowsTools: model.Tools ?? true) { On = AtProvider + provider.Id };
    }

    /// <summary>The name of the model itself, when this is the name of one that may be anywhere. Otherwise null.</summary>
    public static string? AnywhereName(string? name) => name?.EndsWith("@" + AnyDevice, StringComparison.Ordinal) == true ? name[..^2] : null;

    /// <summary>It is one model of Hugging Face, and its name says so. What another program or device wants to have added is not always one.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public bool IsFromHub => Bytes > 0 && MoreFiles is null && File.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase)
        && Name.StartsWith(HuggingFaceModels.Prefix, StringComparison.Ordinal) && Plain(Repo) && Plain(File) && (Eyes is null || Plain(Eyes)) && (Drafts is null || Plain(Drafts)) && Repo.Split('/') is [{ Length: > 0 }, { Length: > 0 }];

    /// <summary>It is one model of Ollama's registry, and its name says so: llama3.2:1b.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public bool IsFromOllama => Bytes > 0 && MoreFiles is null && Repo.StartsWith(AtOllama, StringComparison.Ordinal)
        && OllamaRegistry.Split(Name) is (var model, var tag) && Name == $"{model}:{tag}" && Repo == PageOf(model) && File == tag;

    /// <summary>What <see cref="Repo"/> begins with then. <see cref="File"/> is the tag.</summary>
    const string AtOllama = "ollama.com/";

    static string PageOf(string model) => AtOllama + (model.Contains('/') ? model : "library/" + model);

    /// <summary>The engine does not know how a chat with it is written, or the file does not say it. It is asked in the most common way and answers worse than it could.</summary>
    public bool OtherFormat { get; init; }

    static bool Plain(string path) => path.IndexOfAny(['\\', ':', '?', '#']) < 0 && path.Split('/').All(part => part is not ("" or "." or ".."));

    /// <summary>The part that sees: a file of the same repository beside the model (mmproj). Null: the model cannot be shown pictures. It comes with the download, and the model works without it.</summary>
    public string? Eyes { get; init; }

    /// <summary>The exact size of <see cref="Eyes"/>.</summary>
    public long EyesBytes { get; init; }

    /// <summary>A small model of the same repository that guesses the next words of this one, which then checks several at once (Gemma 4). Null: there is none. Where it helps, it comes with the download: see <see cref="DownloadOn"/>.</summary>
    public string? Drafts { get; init; }

    /// <summary>The exact size of <see cref="Drafts"/>.</summary>
    public long DraftsBytes { get; init; }

    /// <summary>What its download brings to a device.</summary>
    /// <param name="drafts">That device brings <see cref="Drafts"/> as well: <see cref="BrainState.Drafts"/>.</param>
    public long DownloadOn(bool drafts) => Download + (drafts ? DraftsBytes : 0);

    /// <summary>Everything that its download brings everywhere.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public long Download => Bytes + EyesBytes;

    public string Size => InWords(Download);

    /// <summary>What the user has to know about its licence before it is downloaded. Null: nothing out of the ordinary.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public ModelTerms? Terms { get; init; }

    /// <summary>What it takes in memory, when its size does not tell. 0: see <see cref="MemoryWith"/>.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public long Needs { get; init; }

    /// <summary>What has to be in the chip's memory besides a chat, as the library works it out from the whole header. 0: that is not known, or its size tells it well enough.</summary>
    public long Least { get; init; }

    /// <summary>What it takes of ordinary memory: the experts of a mixture, of which every word needs only a few. All of them are there, and the more are on the chip as well, the faster it is.</summary>
    public long Outside { get; init; }

    /// <summary>These figures come from its whole header, and not only from the first kilobytes.</summary>
    public bool LookedInto { get; init; }

    /// <summary>
    /// What it takes at least in the chip's memory, about, with room for a chat of this many tokens. Good for a sign and for a length to begin with, never for a refusal. Measured: Qwen3 0.6B holds 979, 1,214 and
    /// 1,684 MB with 2,048, 4,096 and 8,192.
    /// </summary>
    public long MemoryWith(int chat) => Needs > 0 ? Needs : (Least > 0 ? Least : Bytes + Math.Min(Bytes, 110_000_000)) + (long)CachePerToken * Math.Min(chat, LongestChat);

    /// <summary>The longest chat, up to <paramref name="most"/> tokens, that fits into this much memory with the model. The shortest one when nothing fits.</summary>
    public int ChatWithin(long memory, int most) => LongestWith(most, l => MemoryWith(l) <= memory);

    int LongestWith(int most, Func<int, bool> fits)
    {
        most = Math.Min(most, LongestChat);
        return ModelCatalogue.ChatLengths.Where(l => l < most).Append(most).OrderDescending().FirstOrDefault(fits, Math.Min(most, ModelCatalogue.ShortestChat));
    }

    /// <summary>
    /// How much of a chat it gets to see. What the user has chosen counts, up to what the model was made for: an estimate has been wrong before, and only loading it shows what fits. By itself it leaves a good part
    /// of a chip to the screen and to other programs, and does not take gigabytes of ordinary memory.
    /// </summary>
    /// <param name="chosen">In tokens. 0: nothing is chosen.</param>
    /// <param name="memory">All of the chip's, or of the computer's.</param>
    /// <param name="processor">It runs without a graphics chip.</param>
    /// <param name="grows">Of a mixture that is not all on the chip: the memory for its chat grows with the chat, and until then the experts have it.</param>
    public int ChatOn(int chosen, long memory, bool processor, bool grows = false)
    {
        if (chosen > 0) return Math.Min(chosen, LongestChat);
        if (CachePerToken == 0) return Math.Min(ModelCatalogue.ShortestChat, LongestChat); // what a longer one costs is not known yet
        if (processor) return ChatWithin((long)(memory * 0.6), 8192);
        // A long chat costs nothing here before it is long. On an RTX 2060 (12 GB) Qwen4 35B-A3B wrote 30 to 32 tokens a second in a short chat with room for 32,768 as with room for 262,144, and 23 behind 112,000 (2027-01-02).
        // Where the whole model has room on the chip, nothing is shared, and all of the chat's memory is taken at once.
        if (grows && MemoryWith(ModelCatalogue.ShortestChat) + Outside > memory - ForOthers) return LongestWith(int.MaxValue, l => MemoryWith(l) <= memory - ForOthers);
        var room = (long)(memory * 0.7);
        // The chat takes its memory from the experts. On an RTX 2060 (12 GB) Qwen4 35B-A3B wrote as fast with 32,768 tokens, a sixteenth of the memory, as with 8,192. With 131,072, a quarter, it took a fifth longer (2026-12-28).
        return LongestWith(int.MaxValue, l => MemoryWith(l) + Outside <= room || (MemoryWith(l) <= room && (long)CachePerToken * l <= memory / 10));
    }

    /// <summary>What the screen and other programs need of a graphics chip, about.</summary>
    const long ForOthers = 1_500_000_000;

    /// <summary>A file on Hugging Face.</summary>
    /// <param name="start">What its first kilobytes say. Without that the cost of a chat is not known (0), and it gets a short one until the file is here.</param>
    /// <param name="thinks">Whether it reasons, which its first kilobytes do not say.</param>
    /// <param name="tools">Whether it knows tools, likewise.</param>
    public static ModelInfo From(HubFile file, GGUFModel? start, bool thinks = false, bool tools = false)
    {
        var (owner, repo) = (file.Repo[..file.Repo.IndexOf('/')], file.Repo[(file.Repo.IndexOf('/') + 1)..]);
        return new ModelInfo(file.Name, $"{Gguf().Replace(repo, "")} {VariantOf(file.Name, file.Parts)}", $"By {owner}, from Hugging Face.", file.SizeBytes, file.Repo, file.File,
            start is null ? 0 : (int)ModelRegistry.EstimateKvBytes(start, 1), start is { ContextLength: > 0 } ? (int)Math.Min(start.ContextLength, int.MaxValue) : ModelCatalogue.ShortestChat, Thinks: thinks, KnowsTools: tools).Seeing(file, start).Drafting(file, start?.Architecture);
    }

    /// <summary>With the part that sees, when its repository has one and the engine can show pictures to a model of this kind.</summary>
    public ModelInfo Seeing(HubFile file, GGUFModel? start) => file.VisionFile is { } eyes && (start is null || GGUFGraphBuilder.TakesPictures(start)) ? this with { Eyes = eyes, EyesBytes = file.VisionBytes } : this with { Eyes = null, EyesBytes = 0 };

    /// <summary>With the small model that guesses ahead. Other kinds may have such a file beside them too, but the engine has no use for it.</summary>
    /// <param name="kind">What its file says it is. Null: that is not known yet, and then nothing is promised.</param>
    public ModelInfo Drafting(HubFile file, string? kind) => file.DraftFile is { } drafts && TakesDrafts(kind) ? this with { Drafts = drafts, DraftsBytes = file.DraftBytes } : this with { Drafts = null, DraftsBytes = 0 };

    static bool TakesDrafts(string? kind) => string.Equals(kind, "gemma4", StringComparison.OrdinalIgnoreCase);

    /// <summary>A model of Ollama's registry.</summary>
    /// <param name="header">All of what the file says about itself. Null: that is read when the file is here.</param>
    public static ModelInfo FromOllama(OllamaFile file, GGUFModel? header)
    {
        var model = new ModelInfo(file.Name, file.Name, file.Model.IndexOf('/') is > 0 and var end ? $"By {file.Model[..end]}, from Ollama." : "From Ollama's library.", file.SizeBytes, PageOf(file.Model), file.Tag, 0, ModelCatalogue.ShortestChat);
        return header is null ? model : model.With(header);
    }

    /// <summary>With what its file says.</summary>
    public ModelInfo With(GGUFModel header) => (this with { CachePerToken = Math.Max(1, (int)ModelRegistry.EstimateKvBytes(header, 1)), Least = 0, Outside = 0, LookedInto = true }).Weighed(header) with
    {
        LongestChat = header.ContextLength > 0 ? (int)Math.Min(header.ContextLength, int.MaxValue) : ModelCatalogue.ShortestChat,
        Thinks = ModelRegistry.CanThink(header), KnowsTools = ModelRegistry.KnowsTools(header), OtherFormat = !ModelKinds.KnowsFormat(header),
        Eyes = GGUFGraphBuilder.TakesPictures(header) ? Eyes : null, EyesBytes = GGUFGraphBuilder.TakesPictures(header) ? EyesBytes : 0, // a file beside it is not always for this
        Drafts = TakesDrafts(header.Architecture) ? Drafts : null, DraftsBytes = TakesDrafts(header.Architecture) ? DraftsBytes : 0,
    };

    /// <summary>
    /// Newer kinds do not keep the same of every token in every layer, and mixtures of experts need not be on the chip as a whole: from layers and heads Qwen4 35B-A3B seemed to need 58 GB for a chat of 262,144 tokens, and
    /// it is 11. The library knows, but only for one of its two engines. The other one runs these three kinds, and takes what was measured.
    /// </summary>
    public ModelInfo Weighed(GGUFModel header)
    {
        if (ModelKinds.IsMeasured(header.Architecture)) return this;
        try
        {
            var (shorter, longer) = (ModelNeeds.Of(header, Bytes, ModelCatalogue.ShortestChat), ModelNeeds.Of(header, Bytes, ModelCatalogue.ShortestChat * 2));
            var each = (longer.WorkBytes - shorter.WorkBytes) / ModelCatalogue.ShortestChat;
            return this with { CachePerToken = Math.Max(1, (int)each), Least = shorter.LeastDeviceBytes - each * ModelCatalogue.ShortestChat, Outside = shorter.ExpertBytes };
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return this; } // the engine cannot build it, and says so elsewhere
    }

    /// <summary>The part of its file that is in neither memory.</summary>
    internal long Apart => Outside > 0 ? Math.Max(0, Bytes - Least - Outside) : 0;

    /// <summary>
    /// With the figures of another file of the same model, as far as its own size goes: the chat costs the same. What is in neither memory is taken to be as large in both. Scaled with the rest, it made a file of
    /// 43 GB seem to need less than one of 37 GB (found by Lore, 2026-12-29). See <see cref="ModelWeights"/>.
    /// </summary>
    public ModelInfo Like(ModelInfo looked)
    {
        var apart = Math.Min(looked.Apart, Math.Min(Bytes, looked.Bytes) / 2);
        var larger = (double)(Bytes - apart) / (looked.Bytes - apart);
        // Of a mixture, what has to be on the chip grows more slowly than the experts, because room to work in is a part of it. From the headers of 48 files of Qwen4 35B-A3B and Qwen3 30B-A3B.
        return this with { CachePerToken = looked.CachePerToken, Least = (long)(looked.Least * (looked.Outside > 0 ? Math.Pow(larger, 0.6) : larger)), Outside = (long)(looked.Outside * larger) };
    }

    /// <summary>What tells a file from the others of its repository, for people: "Q4_K_M", or its file's name or path where another file has that, too.</summary>
    /// <param name="name">hf.co/owner/repo:Q4_K_M. Behind the first colon there can be another one.</param>
    /// <param name="parts">How many files it is in.</param>
    public static string VariantOf(string name, int parts) => PlaceAmongParts().Replace(name[(name.IndexOf(':') + 1)..], $" in {parts} files");

    [GeneratedRegex("-[0-9]{5}-of-[0-9]{5}$")]
    private static partial Regex PlaceAmongParts();

    [GeneratedRegex("[-_.]gguf$", RegexOptions.IgnoreCase)]
    private static partial Regex Gguf();

    /// <summary>About how many words fit into a chat of so many tokens.</summary>
    public static string Words(long tokens) => (tokens * 3 / 4) is var words && words >= 1000 ? $"{words / 500 * 500:N0}" : $"{words / 10 * 10}";

    public static string InWords(long bytes) => bytes >= 1_000_000_000 ? $"{bytes / 1e9:0.0} GB" : bytes >= 1_000_000 ? $"{bytes / 1e6:0} MB" : $"{bytes / 1e3:0} KB";
}

/// <param name="Words">Whom the licence does not allow what.</param>
/// <param name="Address">Where the whole of it can be read.</param>
/// <param name="Second">Of another part of the model, with a licence of its own.</param>
public sealed record ModelTerms(string Words, string Address, string? Second = null);

/// <summary>The models to choose from. The page shows this list, and the engine serves it, in a worker of the page or in the desktop app.</summary>
public static class ModelCatalogue
{
    public static readonly IReadOnlyList<ModelInfo> All =
    [
        new("qwen3:0.6b-q8_0", "Qwen3 0.6B", "Small and modern. A good first model for most devices.", 639_446_688, "Qwen/Qwen3-0.6B-GGUF", "Qwen3-0.6B-Q8_0.gguf", 114_688, Thinks: true, KnowsTools: true),
        // Qwen 4 comes early because it is the flagship. It and Gemma 4 have the names that they have when they are found on Hugging Face, so whoever has one already finds it here.
        new("hf.co/unsloth/Qwen4-35B-A3B-GGUF:UD-Q4_K_XL", "Qwen 4 35B", "Our flagship: the most capable model here, and good at programming. Most of it stays in regular memory, so it runs on a 12 GB graphics card, but your PC should have 32 GB of memory. In the desktop app, it wrote about 21 words a second on a GeForce RTX 2060.", 36_616_810_784, "unsloth/Qwen4-35B-A3B-GGUF", "UD-Q4_K_XL/Qwen4-35B-A3B-UD-Q4_K_XL-00001-of-00002.gguf", 21_760, LongestChat: 1_048_576, Thinks: true, KnowsTools: true) { Least = 4_697_035_264, Outside = 21_390_950_400, Eyes = "mmproj-F16.gguf", EyesBytes = 899_283_200 },
        new("hf.co/unsloth/Qwen4-35B-A3B-GGUF:UD-Q2_K_XL", "Qwen 4 35B, smaller version", "The same model, stored less precisely. It's a smaller download and needs less regular memory, but its answers can be a little worse.", 27_681_796_384, "unsloth/Qwen4-35B-A3B-GGUF", "UD-Q2_K_XL/Qwen4-35B-A3B-UD-Q2_K_XL-00001-of-00002.gguf", 21_760, LongestChat: 1_048_576, Thinks: true, KnowsTools: true) { Least = 3_735_532_032, Outside = 13_270_777_856, Eyes = "mmproj-F16.gguf", EyesBytes = 899_283_200 },
        new("hf.co/unsloth/Qwen3.5-0.8B-GGUF:Q4_K_M", "Qwen3.5 0.8B", "Small, and it understands pictures. For most devices.", 532_517_120, "unsloth/Qwen3.5-0.8B-GGUF", "Qwen3.5-0.8B-Q4_K_M.gguf", 12_288, LongestChat: 262_144, Thinks: true, KnowsTools: true) { Least = 917_490_944, Eyes = "mmproj-F16.gguf", EyesBytes = 204_987_232 },
        new("smollm2:360m-instruct-q8_0", "SmolLM2 360M", "Tiny and quick. Loses the thread in longer chats.", 386_404_992, "HuggingFaceTB/SmolLM2-360M-Instruct-GGUF", "smollm2-360m-instruct-q8_0.gguf", 40_960, LongestChat: 8192),
        new("qwen2.5:1.5b-instruct-q4_k_m", "Qwen2.5 1.5B", "Good answers and longer chats without using much memory. Sometimes forgets to use a tool.", 1_117_320_736, "Qwen/Qwen2.5-1.5B-Instruct-GGUF", "qwen2.5-1.5b-instruct-q4_k_m.gguf", 28_672, LongestChat: 32768, KnowsTools: true),
        new("qwen3:1.7b-q8_0", "Qwen3 1.7B", "Clearly better answers. For a device with 4 GB of graphics memory or more.", 1_834_426_016, "Qwen/Qwen3-1.7B-GGUF", "Qwen3-1.7B-Q8_0.gguf", 114_688, Thinks: true, KnowsTools: true),
        new("qwen3:4b-q4_k_m", "Qwen3 4B", "Capable and quick. For a PC with a strong graphics card.", 2_497_280_256, "Qwen/Qwen3-4B-GGUF", "Qwen3-4B-Q4_K_M.gguf", 147_456, Thinks: true, KnowsTools: true),
        new("dory2:4b-q4_k_m", "Dory 2.0 4B", "Good answers for its size, but slower than Qwen3 4B, and it can think for several minutes. English only. For a PC with a strong graphics card.", 2_693_927_584, "niruai/NVIDIA-Nemotron-Labs-Dory2.0-4B-GGUF", "Dory2.0-4B-Q4_K_M.gguf", 61_440, LongestChat: 262_144, Thinks: true, KnowsTools: true) { Least = 3_638_854_912 },
        new("hf.co/unsloth/gemma-4-E4B-it-GGUF:Q4_K_M", "Gemma 4 E4B", "Google's model for everyday questions, and quick at looking at pictures. For a PC with 6 GB of graphics memory or more.", 4_977_171_584, "unsloth/gemma-4-E4B-it-GGUF", "gemma-4-E4B-it-Q4_K_M.gguf", 57_344, LongestChat: 131_072, Thinks: true, KnowsTools: true) { Least = 3_622_210_728, Eyes = "mmproj-F16.gguf", EyesBytes = 990_372_672, Drafts = "MTP/mtp-gemma-4-E4B-it-Q8_0.gguf", DraftsBytes = 98_653_248 },
        new("qwen2.5-coder:1.5b-instruct-q4_k_m", "Qwen2.5 Coder 1.5B", "Made for programming: writes and explains code.", 1_117_320_768, "Qwen/Qwen2.5-Coder-1.5B-Instruct-GGUF", "qwen2.5-coder-1.5b-instruct-q4_k_m.gguf", 28_672, LongestChat: 32768),
        new("tinystories:260k", "Story toy", "A 1 MB toy that just makes up children's stories. Useful for checking that chat works on this device.", 1_185_376, "ggml-org/models", "tinyllamas/stories260K.gguf", 640, LongestChat: 2048, LongestAnswer: 120),
    ];

    /// <summary>
    /// Not for chat: it turns texts into numbers that are close together when the texts mean something similar. It finds the skill that fits a question, and other programs
    /// can search with it in the desktop app.
    /// </summary>
    public static readonly ModelInfo ForSearch = new(AiEmbeddingEngine.AllMiniLm.Name, "MiniLM", "Compares what texts mean. BrainSpawn finds fitting skills with it, and other programs can search your texts. English only.",
        AiEmbeddingEngine.AllMiniLm.ApproxSizeBytes, AiEmbeddingEngine.AllMiniLm.Repo, AiEmbeddingEngine.AllMiniLm.File, 0, LongestChat: AiEmbeddingEngine.AllMiniLm.Embedding!.MaxTokens,
        MoreFiles: AiEmbeddingEngine.AllMiniLm.Embedding!.TokenizerFile is { } words ? [words] : null);

    /// <summary>Not for chat either: it writes down what the user says.</summary>
    public static readonly ModelInfo ForListening = new(AiSpeechEngine.WhisperTiny.Name, "Whisper tiny", "Turns your speech into text so you can dictate messages.",
        AiSpeechEngine.WhisperTiny.ApproxSizeBytes, AiSpeechEngine.WhisperTiny.Repo, AiSpeechEngine.WhisperTiny.File, 0, MoreFiles: AiSpeechEngine.WhisperTiny.MoreFiles);

    /// <summary>And this one reads aloud, with 28 voices (<see cref="NaturalVoice.All"/>).</summary>
    public static readonly ModelInfo ForSpeaking = new(AiVoiceEngine.Kokoro.Name, "Kokoro", "Natural voices for reading aloud and making audio files. English only.",
        AiVoiceEngine.Kokoro.ApproxSizeBytes, AiVoiceEngine.Kokoro.Repo, AiVoiceEngine.Kokoro.File, 0, MoreFiles: AiVoiceEngine.Kokoro.MoreFiles);

    /// <summary>It speaks with a person's own voice (<see cref="RecordedVoice"/>).</summary>
    public static readonly ModelInfo ForOwnVoices = new(AiVoiceEngine.ZipVoice.Name, "ZipVoice", "Speaks in your own voice after you record a few sentences. English only.",
        AiVoiceEngine.ZipVoice.ApproxSizeBytes, AiVoiceEngine.ZipVoice.Repo, AiVoiceEngine.ZipVoice.File, 0, MoreFiles: AiVoiceEngine.ZipVoice.MoreFiles)
    {
        Needs = AiVoiceEngine.ZipVoiceNeededBytes, FilesElsewhere = AiVoiceEngine.ZipVoice.FilesElsewhere,
        Terms = new("Its license (CC BY-NC) doesn't allow commercial use.", "https://huggingface.co/k2-fsa/ZipVoice"),
    };

    /// <summary>They draw pictures. The first one is the better one, and the second is for devices with less memory.</summary>
    public static readonly IReadOnlyList<ModelInfo> Painters =
    [
        Painter(AiImageEngine.Flux2Klein, "FLUX.2 klein", "Creates pictures from your description and edits your own, up to 1024 x 1024. Its license (Apache 2.0) allows any use."),
        Painter(AiImageEngine.SdTurbo, "SD-Turbo", "Creates pictures from your description, up to 512 x 512. Its license (Stability AI) doesn't allow commercial use."),
    ];

    static ModelInfo Painter(HubModelOption files, string title, string about)
        => new(files.Name, title, about, files.ApproxSizeBytes, files.Repo, files.File, 0, MoreFiles: files.MoreFiles) { Needs = Painting(files.Name)!.NeededBytes };

    /// <summary>What one of the <see cref="Painters"/> can draw.</summary>
    public static ImageModelOption? Painting(string? name) => AiImageEngine.Known.FirstOrDefault(m => m.Name == name);

    /// <summary>It makes videos.</summary>
    public static readonly ModelInfo ForVideo = new(AiVideoEngine.LtxVideo.Name, "LTX-Video", "Creates videos up to 5 seconds long from your description, without sound. They can start and end with your own pictures.",
        AiVideoEngine.LtxVideo.ApproxSizeBytes, AiVideoEngine.LtxVideo.Repo, AiVideoEngine.LtxVideo.File, 0, MoreFiles: AiVideoEngine.LtxVideo.MoreFiles)
    {
        Needs = Filming.NeededBytes,
        Terms = new("Its license (Lightricks) prohibits some uses. Companies with annual revenue of $10 million or more must buy a license for commercial use.", "https://models.spawndev.com/LostBeard/LTX-Video-2B-0.9.8-distilled-ILGPU/resolve/main/LICENSE.txt"),
    };

    /// <summary>What <see cref="ForVideo"/> can make.</summary>
    public static VideoModelOption Filming => AiVideoEngine.Known[0];

    /// <summary>It makes 3D objects.</summary>
    public static readonly ModelInfo ForObjects = new(AiMeshEngine.Trellis2.Name, "TRELLIS.2", "Turns a picture into a 3D object for games, films and 3D software. Built with DINOv3.",
        AiMeshEngine.Trellis2.ApproxSizeBytes, AiMeshEngine.Trellis2.Repo, AiMeshEngine.Trellis2.File, 0, MoreFiles: AiMeshEngine.Trellis2.MoreFiles)
    {
        Needs = AiMeshEngine.Known[0].NeededBytes, FilesElsewhere = AiMeshEngine.Trellis2.FilesElsewhere,
        Terms = new("The part that removes the background (BRIA RMBG-1.4) doesn't allow commercial use, and the part that analyzes the picture is under Meta's DINOv3 license.",
            "https://bria.ai/bria-huggingface-model-license-agreement/", "https://ai.meta.com/resources/models-and-libraries/dinov3-license"),
    };

    /// <summary>Those that make something for the library.</summary>
    public static readonly IReadOnlyList<ModelInfo> Makers = [.. Painters, ForVideo, ForObjects, ForSpeaking, ForOwnVoices];

    public static readonly IReadOnlyList<ModelInfo> NotForChat = [.. Makers, ForListening, ForSearch];

    /// <summary>In tokens: how much of a chat a model sees in a browser when nothing is chosen for it, its answer included, and the least it gets in the desktop app.</summary>
    public const int ShortestChat = 4096;

    /// <summary>In tokens: how much a model may think before it answers, on top of the answer's own length.</summary>
    public const int LongestThought = 2048;

    /// <summary>What the desktop app offers. A model gets no more than it was made for.</summary>
    public static readonly IReadOnlyList<int> ChatLengths = [ShortestChat, 8192, 16384, 32768, 65536, 131_072, 262_144, 524_288, 1_048_576];

    public static ModelInfo Default => All[0];
    public static ModelInfo ForLargeDevices => Find("qwen3:1.7b-q8_0")!;

    /// <summary>For a browser that can't use a graphics chip. The next larger one has made the page crash on a phone.</summary>
    public static ModelInfo ForProcessorsInBrowsers => Find("smollm2:360m-instruct-q8_0")!;
    public static ModelInfo? Find(string? name) => All.FirstOrDefault(m => m.Name == name) ?? (name is not null && Earlier.TryGetValue(name, out var now) ? All.First(m => m.Name == now) : null);

    /// <summary>What some of ours were called when a user added them, before they were on the list. Chats and settings still use these names.</summary>
    static readonly IReadOnlyDictionary<string, string> Earlier = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["hf.co/unsloth/Qwen4-35B-A3B-GGUF:Q4_K_XL"] = "hf.co/unsloth/Qwen4-35B-A3B-GGUF:UD-Q4_K_XL", // up to 0.3.7
        ["hf.co/unsloth/Qwen4-35B-A3B-GGUF:Q2_K_XL"] = "hf.co/unsloth/Qwen4-35B-A3B-GGUF:UD-Q2_K_XL",
    };

    /// <summary>A model that somebody has added is one of ours, by its name or by its file.</summary>
    public static bool IsOurs(ModelInfo added) => Known(added.Name) is not null || !added.Private && added.Repo.Length > 0 && All.Any(m => m.Repo == added.Repo && m.File == added.File);

    /// <summary>One of ours, for chat or not.</summary>
    public static ModelInfo? Known(string? name) => Find(name) ?? NotForChat.FirstOrDefault(m => m.Name == name);

    public static void Register(AiWorkerServerOptions options)
    {
        options.MaxSeqLen = ShortestChat;
        options.MaxOutputTokens = All.Max(m => m.LongestAnswer) + LongestThought;
        options.ServerTools = false; // they would load an image model nobody agreed to
        foreach (var m in All) options.Models.Add(new HubModelOption(m.Name, m.Repo, m.File, m.Bytes, m.About) { Thinks = m.Thinks, VisionFile = m.Eyes, VisionBytes = m.EyesBytes });
        options.Models.Add(AiSpeechEngine.WhisperTiny);
        options.Models.Add(AiEmbeddingEngine.AllMiniLm);
        options.Models.AddRange([AiVoiceEngine.Kokoro, AiVoiceEngine.ZipVoice]);
        options.Models.AddRange([AiImageEngine.Flux2Klein, AiImageEngine.SdTurbo, AiVideoEngine.LtxVideo, AiMeshEngine.Trellis2]);
    }
}
