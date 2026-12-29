using System.Collections.Concurrent;
using System.Globalization;
using System.Text.RegularExpressions;
using SpawnDev.AI.Server;
using SpawnDev.ILGPU.ML.GGUF;
using SpawnDev.ILGPU.ML.Kernels;
using SpawnDev.ILGPU.ML.Preprocessing;

namespace BrainSpawn.Brain;

/// <summary>Whether BrainSpawn's engine can run a model.</summary>
public enum Works
{
    /// <summary>Models of this kind and size have given right answers.</summary>
    Checked,

    /// <summary>The engine knows the kind, but nobody has confirmed right answers for this size.</summary>
    Untried,

    /// <summary>The engine knows the kind and not the format of its chats. The model answers, but worse than it could: DeepSeek R1 1.5B got 5 of 7 right and wrote signs of another format into its answers (2026-12-25).</summary>
    Partly,

    /// <summary>The engine does not know the kind. It would load it all the same, and the answers could be nonsense. So it is not offered.</summary>
    No,
}

/// <summary>Whether a model has room in the memory of a device.</summary>
public enum Fitting
{
    /// <summary>A browser does not say how much memory the graphics chip has.</summary>
    Unknown,
    Well,

    /// <summary>With short chats only.</summary>
    Tight,
    No,
}

public static partial class ModelKinds
{
    /// <summary>
    /// By what the file says of itself. The library knows which kinds it builds, and which of them gave the same words as another engine. It says so for a kind and not for a size, so *Works* also needs a model of
    /// about this size that gave right answers.
    /// </summary>
    /// <param name="architecture">"general.architecture" of the file.</param>
    /// <param name="parameters">How many numbers the model has. 0: unknown.</param>
    public static Works Of(string? architecture, long parameters) => GgufSupport.OfKind(architecture) switch
    {
        GgufStanding.NotSupported => Works.No,
        _ when GgufSupport.TaskOfKind(architecture!) != GgufTask.Text => Works.No, // it runs, but it has nothing to say
        GgufStanding.Checked when IsTried(architecture!, parameters) => Works.Checked,
        _ => Works.Untried,
    };

    /// <summary>From trials with BrainSpawn itself, and from the makers of the engine: a real file of this model wrote the same words as with llama.cpp (2026-12-28).</summary>
    static bool IsTried(string architecture, long parameters) => architecture switch
    {
        "qwen2" or "qwen3" or "llama" => true,
        "qwen4exp" => parameters is > 30_000_000_000 and < 60_000_000_000, // the 35B-A3B. The hub counts its tables as well and says 56 billion
        "dory2" or "mistral3" or "phi3" or "smollm3" => parameters is > 2_500_000_000 and < 4_500_000_000, // Dory 2.0 4B, Ministral 3 3B, Phi-4-mini, SmolLM3 3B
        "lfm2moe" => parameters is > 7_000_000_000 and < 10_000_000_000, // LFM2 8B-A1B
        "gpt-oss" => parameters is > 19_000_000_000 and < 23_000_000_000, // the 20B
        "qwen35" => parameters is > 0 and < 1_000_000_000,
        "gemma3" => parameters is > 0 and < 500_000_000,
        "gemma4" => parameters is > 0 and < 14_000_000_000, // E2B, E4B and the 12B; the larger ones are mixtures of experts
        "lfm2" => parameters is > 1_000_000_000 and < 1_500_000_000, // 7 of 7 with ILGPU.ML 5.8.86, a question about 1,400 tokens of text among them
        _ => false,
    };

    /// <summary>
    /// A model of the hub, by all that a search says of it. One in twelve of the popular ones comes only in formats that the engine does not read (22 of 279, 2026-12-25), and one in three wants a chat format that
    /// it does not know (126 of 395 of the kinds qwen2, qwen3 and llama).
    /// </summary>
    public static Works Of(HubRepo repo) => !HasReadable(repo.Quantizations, repo.Architecture) ? Works.No : Of(repo.Architecture, repo.Parameters) is not Works.No and var works ? repo.KnownFormat ? works : Works.Partly : Works.No;

    /// <summary>
    /// What to search for besides the most downloaded of all, to find the kinds that work. Of those 100 only 4 have room in 2 GB of graphics memory and 26 in 8 GB. With the most downloaded of each kind it is 94 and 306, of
    /// 559 that the engine can build (2026-12-25, ILGPU.ML 5.8.86).
    /// </summary>
    public static readonly IReadOnlyList<string> Popular = ["qwen3", "qwen2.5", "llama-3", "smollm", "gemma-3", "lfm2", "mistral", "qwen3.5", "gemma-4", "qwen4", "ministral", "granite", "phi"];

    /// <summary>
    /// How large a model of the hub is. The hub looks into one file of a repository, and that can be a small helper: it reported 1.9 billion for a Qwen3.8 27B (1 of 313, 2026-12-25), which then seemed to fit
    /// everywhere. So the name counts when it says more. Not when one of its numbers fits what is reported: "8B-from-235B" has 8.
    /// </summary>
    public static long SizeOf(string name, long reported)
    {
        if (reported <= 0) return reported;
        var said = SaidBy(name);
        return said.Count == 0 || said.Exists(s => s > reported * 0.6 && s < reported * 1.7) ? reported : Math.Max(reported, (long)said.Max());
    }

    /// <summary>The size that people know it by. The hub counts Qwen 4's tables as well, and says 56 billion for what everybody calls the 35B.</summary>
    public static long KnownAs(string name, long parameters) => SaidBy(name).Where(s => s > parameters * 0.6 && s < parameters * 1.7).OrderBy(s => Math.Abs(s - parameters)).Select(s => (long)s).FirstOrDefault(parameters);

    static List<double> SaidBy(string name) =>
        [.. Said().Matches(name[(name.LastIndexOf('/') + 1)..]).Select(m => double.Parse(m.Groups[1].ValueSpan, CultureInfo.InvariantCulture) * (m.Groups[2].Value is "B" or "b" ? 1e9 : 1e6))];

    [GeneratedRegex(@"(?<![A-Za-z0-9.])([0-9]{1,4}(?:\.[0-9]{1,3})?)([BbMm])(?![A-Za-z0-9])")]
    private static partial Regex Said();

    /// <summary>What people call the models of a kind. Many makers use the kind "llama" for models of their own.</summary>
    public static string FamilyOf(string? architecture) => architecture switch
    {
        null or "" => "Unknown",
        "qwen4exp" => "Qwen 4", "qwen35" or "qwen35moe" => "Qwen3.5 to 3.8", "qwen3" or "qwen3moe" => "Qwen3", "qwen3vl" or "qwen3vlmoe" => "Qwen3-VL", "qwen3next" => "Qwen3-Next", "qwen2" or "qwen2moe" => "Qwen2 and 2.5", "qwen2vl" => "Qwen2-VL",
        "llama" => "Llama and similar", "gpt-oss" => "gpt-oss", "smollm3" => "SmolLM3", "dory2" => "Dory 2.0", "k2-horizon" => "K2-Horizon", "seed_oss" => "Seed-OSS", "muse-glimmer" => "Muse Glimmer",
        _ when architecture.StartsWith("gemma", StringComparison.Ordinal) => architecture.Length > 5 && char.IsDigit(architecture[5]) ? $"Gemma {architecture[5..]}" : "Gemma",
        _ when architecture.StartsWith("inkling2", StringComparison.Ordinal) => "Inkling 2",
        _ when architecture.StartsWith("deepseek", StringComparison.Ordinal) => "DeepSeek",
        _ when architecture.StartsWith("granite", StringComparison.Ordinal) => "Granite",
        _ when architecture.StartsWith("nemotron", StringComparison.Ordinal) => "Nemotron",
        _ when architecture.StartsWith("mistral", StringComparison.Ordinal) => "Mistral",
        _ when architecture.StartsWith("minicpm", StringComparison.Ordinal) => "MiniCPM",
        _ when architecture.StartsWith("phi", StringComparison.Ordinal) => "Phi",
        _ when architecture.StartsWith("glm", StringComparison.Ordinal) || architecture == "chatglm" => "GLM",
        _ when architecture.StartsWith("lfm", StringComparison.Ordinal) => "LFM",
        _ => architecture,
    };

    /// <summary>
    /// Whether a file only helps another one: it guesses words ahead (mtp, dflash, dspark, draft), sees pictures (mmproj), or says what mattered when a file was made smaller (imatrix). One in three of 196 popular repositories
    /// has some beside the model (2026-12-28), often the smallest files there. Only the name says so before the download. "Qwen3.5-9B-MTP-Q4_K_M" is a whole model.
    /// </summary>
    /// <param name="file">Its name, with or without folders.</param>
    public static bool IsHelper(string file) => Helper().IsMatch(file[(file.LastIndexOf('/') + 1)..]);

    [GeneratedRegex(@"^(mtp|draft|dspark|imatrix)[-_.]|(^|[-_.])(mmproj|dflash\d*)[-_.]", RegexOptions.IgnoreCase)]
    private static partial Regex Helper();

    /// <summary>Whether the engine reads what a file of this name holds. The library is asked, because newer versions read more.</summary>
    public static bool IsReadable(string quantization, string? architecture) => Readable.GetOrAdd((quantization, architecture == "qwen35"), static q => Reads(q.Quantization, q.InOnePiece));

    static readonly ConcurrentDictionary<(string Quantization, bool InOnePiece), bool> Readable = new(); // hundreds of repositories, about 40 names, and a page asks at every change

    static bool Reads(string quantization, bool inOnePiece)
    {
        if (quantization == "F32") return true; // the other engine's
        var name = Mix().Replace(quantization, "");
        // A file is called after most of its parts. Others are in more bits, and in IQ3_XXS some in fewer: from the headers of 31 files of 3 makers (2026-12-26) and of those that were tried.
        string[] parts = name switch
        {
            "Q4_K" => quantization is "Q4_K" or "Q4_K_M" ? [name, "Q6_K"] : [name, "Q5_K", "Q6_K"],
            "Q5_K" => [name, "Q6_K"],
            "IQ4_XS" or "IQ4_NL" => [name, "Q5_K", "Q6_K"],
            "IQ3_M" or "IQ3_S" => ["IQ3_S", "Q4_K", "Q6_K"],
            "IQ3_XS" => ["IQ3_XXS", "IQ3_S", "Q4_K", "Q6_K"],
            "IQ3_XXS" => [name, "IQ3_S", "IQ2_S", "Q4_K", "Q5_K"],
            _ => [name],
        };
        if (inOnePiece && name is "Q4_K") parts = [.. parts, "Q5_K"]; // its attention is in one piece, and llama.cpp keeps such pieces in more bits
        return parts.All(p => Enum.TryParse<GGMLType>(p, out var type) && FusedDequantMatMul.Accepts(type));
    }

    [GeneratedRegex("(?<=_K)_(XS|S|M|L|XL)$")]
    private static partial Regex Mix();

    /// <summary>What keeps the engine from running a model, for the user. Null: nothing does.</summary>
    public static string? InTheWay(GgufSupport support) => support.Task != GgufTask.Text ? NotForChat : support.Runs ? null : $"BrainSpawn can't run this model yet. Reason: {support.Missing[0]}.";

    /// <summary>What the complete header of a file says against a chat with it here, in a sentence for the user. Null: nothing.</summary>
    public static string? WhyNot(GGUFModel header, long bytes) => IsForSearch(header.Architecture) ? NotForChat : InTheWay(GgufSupport.Of(header, bytes));

    /// <summary>For the user, of a model that makes vectors or puts search results in order. Some are of a kind that chats otherwise (Qwen3 Embedding), and only the header of the file tells.</summary>
    public const string NotForChat = "This model is for searching text or pictures. It can't chat.";

    /// <summary>For the user, when the header cannot be read at all.</summary>
    public const string Damaged = "This file is damaged or isn't a model.";

    /// <summary>These have nothing to say.</summary>
    public static bool IsForSearch(string architecture) => architecture.Contains("bert", StringComparison.OrdinalIgnoreCase) || architecture is "clip" or "t5encoder";

    /// <summary>Whether the engine writes a chat as this model has learned it.</summary>
    public static bool KnowsFormat(GGUFModel header) => ChatTemplates.DetectChatFormat(header) != ChatTemplates.ChatFormat.Unknown;

    /// <summary>
    /// Three bits and fewer. The engine calculates such a file as llama.cpp does (96 of 96 words the same), and it still answers worse: Qwen3 1.7B in IQ3_XS called Venus the red planet and gave a week 4 days (2026-12-26).
    /// </summary>
    public static bool IsCoarse(string file) => Coarse().IsMatch(file);

    [GeneratedRegex("(?<![A-Za-z0-9])I?Q[1-3]_", RegexOptions.IgnoreCase)]
    private static partial Regex Coarse();

    /// <param name="quantizations">Of all files of a repository. None: nobody knows.</param>
    public static bool HasReadable(IReadOnlyList<string> quantizations, string? architecture) => quantizations.Count == 0 || quantizations.Any(q => IsReadable(q, architecture));

    /// <param name="memory">Of the device, as much of it as models may take. 0: unknown.</param>
    public static Fitting In(this ModelInfo model, long memory) => Of(model.MemoryWith(ModelCatalogue.ShortestChat), model.MemoryWith(ModelCatalogue.ShortestChat * 2), memory);

    /// <summary>The kinds whose memory follows from the size of the file, as measured. The engine that runs them is not the one that the library's figures are for.</summary>
    public static bool IsMeasured(string? architecture) => architecture is "qwen2" or "qwen3" or "llama";

    /// <summary>
    /// What a mixture of experts has to have on the chip, about, by its name. The rest of it can stay in ordinary memory. 0: it is none. From the headers of six real ones (2026-12-28): 3.0 to 4.7 GB with 3 billion active
    /// numbers (Qwen3 Coder 30B, Qwen3.6 and Qwen4 35B), 5.1 with 4 (Gemma 4 26B), and 3.6 of 12.5 GB for gpt-oss 20B, whose name does not say it.
    /// </summary>
    public static long PartOf(HubRepo repo)
    {
        if (repo.Parameters <= 0 || Pace.ReadsAll(repo.Id + " " + repo.Architecture)) return 0;
        var whole = NeedsOf(repo).Usual;
        return Math.Min(whole, Active().Match(repo.Id) is { Success: true } active ? 1_700_000_000 + (long)(double.Parse(active.Groups[1].ValueSpan, CultureInfo.InvariantCulture) * 900_000_000) : whole / 3);
    }

    [GeneratedRegex(@"(?<![A-Za-z0-9])A([0-9]{1,3}(?:\.[0-9]{1,2})?)B(?![A-Za-z0-9])", RegexOptions.IgnoreCase)]
    private static partial Regex Active();

    /// <summary>
    /// Before its files are looked at, by their names: as it would be in the usual 4 bits. Where that does not fit, a smaller file can. It counts as tight.
    /// </summary>
    /// <param name="memory">Of the device, as much of it as models may take. 0: unknown.</param>
    public static Fitting Guess(HubRepo repo, long memory)
    {
        if (repo.Parameters <= 0 || memory <= 0) return Fitting.Unknown;
        var (usual, least) = FilesOf(repo);
        var smallest = MemoryOf(repo.Parameters, 1, least);
        return Of(MemoryOf(repo.Parameters, 1, usual), MemoryOf(repo.Parameters, 2, usual), memory) is not Fitting.No and var fit ? fit : smallest <= memory || PartOf(repo) is > 0 and var part && part <= memory ? Fitting.Tight : Fitting.No;
    }

    /// <summary>The memory its usual file needs, about, and what the smallest one needs that can be read here.</summary>
    public static (long Usual, long Least) NeedsOf(HubRepo repo) => FilesOf(repo) is var (usual, least) ? (MemoryOf(repo.Parameters, 1, usual), MemoryOf(repo.Parameters, 1, least)) : default;

    /// <summary>The size of its usual file, about.</summary>
    public static long SizeOf(HubRepo repo) => Math.Max(0, repo.Parameters) * FilesOf(repo).Usual / 100;

    const int UsualBytes = 61;

    /// <summary>What 100 numbers take in the file that is nearest to the usual 4 bits, and in the smallest one. Some models come in 8 or 16 bits only.</summary>
    static (int Usual, int Least) FilesOf(HubRepo repo)
    {
        var (usual, least) = (0, int.MaxValue);
        foreach (var quantization in repo.Quantizations)
        {
            if (!IsReadable(quantization, repo.Architecture)) continue;
            var bytes = Bytes.GetOrAdd(quantization, BytesOf);
            if (Math.Abs(bytes - UsualBytes) < Math.Abs(usual - UsualBytes)) usual = bytes;
            least = Math.Min(least, bytes);
        }
        return least == int.MaxValue ? (UsualBytes, UsualBytes) : (usual == 0 ? least : usual, least);
    }

    static readonly ConcurrentDictionary<string, int> Bytes = new();

    /// <summary>What 100 numbers take in a file, from the sizes of real ones (2026-12-26, those of three bits and fewer 2026-12-28).</summary>
    static int BytesOf(string quantization) => quantization is "Q3_K_S" ? 46 : quantization is "Q3_K_L" ? 54 : Mix().Replace(quantization, "") switch
    {
        "IQ1_S" => 26, "IQ1_M" => 28, "IQ2_XXS" => 30, "IQ2_XS" => 33, "IQ2_S" => 35, "IQ2_M" => 37, "Q2_K" => 40, "Q3_K" => 50,
        "IQ3_XXS" => 42, "IQ3_XS" => 45, "IQ3_S" => 47, "IQ3_M" => 48, "IQ4_XS" => 57, "IQ4_NL" or "Q4_0" => 59, "Q4_1" => 64, "Q5_0" => 69, "Q5_K" => 71, "Q6_K" => 83, "Q8_0" => 107, "F16" or "BF16" => 200, "F32" => 400,
        _ => UsualBytes,
    };

    /// <summary>The memory it takes, about, with room for so many times the shortest chat. 0: unknown.</summary>
    /// <param name="bytes100">What 100 of its numbers take. The usual 4 bits, if nothing is said.</param>
    public static long MemoryOf(long parameters, int chats = 1, int bytes100 = UsualBytes)
    {
        var bytes = Math.Max(0, parameters) * bytes100 / 100;
        return bytes + Math.Min(bytes, 110_000_000) + chats * Math.Min(bytes, 600_000_000); // a chat of 4,096 tokens takes 120 to 670 MB, with 0.6 to 8 billion parameters
    }

    static Fitting Of(long atLeast, long well, long memory) => memory <= 0 ? Fitting.Unknown : atLeast > memory ? Fitting.No : well <= memory * 0.82 ? Fitting.Well : Fitting.Tight; // as the length of a chat is chosen: 70 % of a chip's memory by itself, 85 % at most
}
