using System.Globalization;
using System.Text.RegularExpressions;
using SpawnDev.AI.Server;
using SpawnDev.ILGPU.ML.GGUF;
using SpawnDev.ILGPU.ML.Kernels;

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
    /// By what the file says of itself. Which have been checked is from the makers of the engine (ILGPU.ML 5.8.85, asked on 2026-12-25) and from trials with BrainSpawn itself. When the library can say it,
    /// it is to be asked instead: a list like this gets old.
    /// </summary>
    /// <param name="architecture">"general.architecture" of the file.</param>
    /// <param name="parameters">How many numbers the model has. 0: unknown.</param>
    public static Works Of(string? architecture, long parameters) => architecture switch
    {
        "qwen2" or "qwen3" or "llama" => Works.Checked,
        "qwen35" => parameters is > 0 and < 1_000_000_000 ? Works.Checked : Works.Untried,
        "gemma3" => parameters is > 0 and < 500_000_000 ? Works.Checked : Works.Untried,
        "lfm2" => Works.Untried, // up to ILGPU.ML 5.8.85 the factors of its last norm are left out, so its right answers in our trials prove nothing. To be tried again with 5.8.86
        "gemma4" => parameters is > 10_000_000_000 and < 14_000_000_000 ? Works.Checked : Works.No, // the 12B; the small ones need the next version of the engine, and the large ones are mixtures of experts
        "mistral" or "mistral3" => Works.Untried,
        _ => Works.No,
    };

    /// <summary>
    /// A model of the hub, by all that a search says of it. One in twelve of the popular ones comes only in formats that the engine does not read (22 of 279, 2026-12-25), and one in three wants a chat format that
    /// it does not know (126 of 395 of the kinds qwen2, qwen3 and llama).
    /// </summary>
    public static Works Of(HubRepo repo) => !HasReadable(repo.Quantizations, repo.Architecture) ? Works.No : Of(repo.Architecture, repo.Parameters) is not Works.No and var works ? repo.KnownFormat ? works : Works.Partly : Works.No;

    /// <summary>
    /// What to search for to find the kinds that work. Among the 100 most downloaded of all only 32 do, and with 2 GB of graphics memory one of those has room; the most downloaded of each kind make it 279 and 85
    /// (2026-12-25).
    /// </summary>
    public static readonly IReadOnlyList<string> Popular = ["qwen3", "qwen2.5", "llama-3", "smollm", "gemma-3", "lfm2", "mistral", "qwen3.5"];

    /// <summary>
    /// The general engine runs it, not the fast one. With ILGPU.ML 5.8.85 it reads a whole chat in one step: 1,700 tokens for LFM2 1.2B took longer than Windows allows a graphics chip (GeForce 940MX,
    /// 2026-12-25), and the driver was reset. So the user is told that it is for short chats, until the engine reads in parts.
    /// </summary>
    public static bool ForShortChats(string? architecture) => architecture is not ("qwen2" or "qwen3" or "llama") && Of(architecture, 0) is not Works.No || architecture == "gemma4";

    /// <summary>
    /// How large a model of the hub is. The hub looks into one file of a repository, and that can be a small helper: it reported 1.9 billion for a Qwen3.8 27B (1 of 313, 2026-12-25), which then seemed to fit
    /// everywhere. So the name counts when it says more. Not when one of its numbers fits what is reported: "8B-from-235B" has 8.
    /// </summary>
    public static long SizeOf(string name, long reported)
    {
        if (reported <= 0) return reported;
        var said = Said().Matches(name[(name.LastIndexOf('/') + 1)..]).Select(m => double.Parse(m.Groups[1].ValueSpan, CultureInfo.InvariantCulture) * (m.Groups[2].Value is "B" or "b" ? 1e9 : 1e6)).ToList();
        return said.Count == 0 || said.Exists(s => s > reported * 0.6 && s < reported * 1.7) ? reported : Math.Max(reported, (long)said.Max());
    }

    [GeneratedRegex(@"(?<![A-Za-z0-9.])(\d{1,4}(?:\.\d{1,3})?)([BbMm])(?![A-Za-z0-9])")]
    private static partial Regex Said();

    /// <summary>Whether the engine reads what a file of this name holds. The library is asked, because newer versions read more.</summary>
    public static bool IsReadable(string quantization, string? architecture)
    {
        if (quantization == "F32") return true; // the other engine's
        var name = Mix().Replace(quantization, "");
        // Files of the K kind keep some of their parts in more bits: Q4_K_S has some in Q5_K, all of them their last one in Q6_K.
        string[] parts = name is "Q4_K" ? quantization is "Q4_K" or "Q4_K_M" ? [name, "Q6_K"] : [name, "Q5_K", "Q6_K"] : name is "Q5_K" ? [name, "Q6_K"] : [name];
        if (architecture == "qwen35" && name is "Q4_K") parts = [.. parts, "Q5_K"]; // its attention is in one piece, and llama.cpp keeps such pieces in more bits
        return parts.All(p => Enum.TryParse<GGMLType>(p, out var type) && FusedDequantMatMul.Accepts(type));
    }

    [GeneratedRegex("(?<=_K)_(XS|S|M|L|XL)$")]
    private static partial Regex Mix();

    /// <param name="quantizations">Of all files of a repository. None: nobody knows.</param>
    public static bool HasReadable(IReadOnlyList<string> quantizations, string? architecture) => quantizations.Count == 0 || quantizations.Any(q => IsReadable(q, architecture));

    /// <param name="memory">Of the device, as much of it as models may take. 0: unknown.</param>
    public static Fitting In(this ModelInfo model, long memory) => Of(model.MemoryWith(ModelCatalogue.ShortestChat), model.MemoryWith(ModelCatalogue.ShortestChat * 2), memory);

    /// <summary>Before its files are looked at: as it would be in the usual 4 bits.</summary>
    public static Fitting Guess(long parameters, long memory) => parameters <= 0 ? Fitting.Unknown : Of(MemoryOf(parameters, 1), MemoryOf(parameters, 2), memory);

    /// <summary>The memory it takes in the usual 4 bits, about, with room for so many times the shortest chat. 0: unknown.</summary>
    public static long MemoryOf(long parameters, int chats = 1)
    {
        var bytes = Math.Max(0, parameters) * 61 / 100;
        return bytes + Math.Min(bytes, 110_000_000) + chats * Math.Min(bytes, 600_000_000); // a chat of 4,096 tokens takes 120 to 670 MB, with 0.6 to 8 billion parameters
    }

    static Fitting Of(long atLeast, long well, long memory) => memory <= 0 ? Fitting.Unknown : atLeast > memory ? Fitting.No : well <= memory * 0.82 ? Fitting.Well : Fitting.Tight; // as the length of a chat is chosen: 70 % of a chip's memory by itself, 85 % at most
}
