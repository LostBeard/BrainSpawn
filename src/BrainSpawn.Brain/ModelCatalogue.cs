using SpawnDev.AI.Server;

namespace BrainSpawn.Brain;

/// <summary>A model BrainSpawn offers.</summary>
/// <param name="Bytes">The exact size of the file it downloads.</param>
/// <param name="CachePerToken">What it keeps in memory of each token of a chat, in bytes: layers x key/value heads x (key + value length) x 2, from the file's header.</param>
/// <param name="LongestChat">In tokens, about three quarters of a word each: the longest chat it was made for, its answer included.</param>
/// <param name="LongestAnswer">In tokens.</param>
public sealed record ModelInfo(string Name, string Title, string About, long Bytes, string Repo, string File, int CachePerToken, int LongestChat = 40960, int LongestAnswer = 2048)
{
    public string Size => InWords(Bytes);

    /// <summary>What it takes in memory with room for a chat of this many tokens. Measured: Qwen3 0.6B holds 979, 1,214 and 1,684 MB with 2,048, 4,096 and 8,192.</summary>
    public long MemoryWith(int chat) => Bytes + Math.Min(Bytes, 110_000_000) + (long)CachePerToken * Math.Min(chat, LongestChat);

    /// <summary>The longest chat, up to <paramref name="most"/> tokens, that fits into this much memory with the model. The shortest one when nothing fits.</summary>
    public int ChatWithin(long memory, int most)
    {
        most = Math.Min(most, LongestChat);
        return ModelCatalogue.ChatLengths.Where(l => l < most).Append(most).OrderDescending().FirstOrDefault(l => MemoryWith(l) <= memory, Math.Min(most, ModelCatalogue.ShortestChat));
    }

    public static string InWords(long bytes) => bytes >= 1_000_000_000 ? $"{bytes / 1e9:0.0} GB" : bytes >= 1_000_000 ? $"{bytes / 1e6:0} MB" : $"{bytes / 1e3:0} KB";
}

/// <summary>The models to choose from. The page shows this list, and the engine serves it, in a worker of the page or in the desktop app.</summary>
public static class ModelCatalogue
{
    public static readonly IReadOnlyList<ModelInfo> All =
    [
        new("qwen3:0.6b-q8_0", "Qwen3 0.6B", "Small and modern. A good first model for most devices.", 639_446_688, "Qwen/Qwen3-0.6B-GGUF", "Qwen3-0.6B-Q8_0.gguf", 114_688),
        new("smollm2:360m-instruct-q8_0", "SmolLM2 360M", "Tiny and quick. Loses the thread in longer chats.", 386_404_992, "HuggingFaceTB/SmolLM2-360M-Instruct-GGUF", "smollm2-360m-instruct-q8_0.gguf", 40_960, LongestChat: 8192),
        new("qwen3:1.7b-q8_0", "Qwen3 1.7B", "Clearly better answers. Needs a device with about 4 GB of graphics memory.", 1_834_426_016, "Qwen/Qwen3-1.7B-GGUF", "Qwen3-1.7B-Q8_0.gguf", 114_688),
        new("qwen3:4b-q4_k_m", "Qwen3 4B", "The most capable here. For a PC with a strong graphics card.", 2_497_280_256, "Qwen/Qwen3-4B-GGUF", "Qwen3-4B-Q4_K_M.gguf", 147_456),
        new("tinystories:260k", "Story toy", "A 1 MB toy that only babbles children's stories. It shows whether chat works on this device.", 1_185_376, "ggml-org/models", "tinyllamas/stories260K.gguf", 640, LongestChat: 2048, LongestAnswer: 120),
    ];

    /// <summary>In tokens: how much of a chat a model sees in a browser, its answer included, and the least it gets in the desktop app.</summary>
    public const int ShortestChat = 4096;

    /// <summary>What the desktop app offers.</summary>
    public static readonly IReadOnlyList<int> ChatLengths = [ShortestChat, 8192, 16384, 32768];

    public static ModelInfo Default => All[0];
    public static ModelInfo ForLargeDevices => All[2];
    public static ModelInfo? Find(string? name) => All.FirstOrDefault(m => m.Name == name);

    public static void Register(AiWorkerServerOptions options)
    {
        options.MaxSeqLen = ShortestChat;
        options.MaxOutputTokens = All.Max(m => m.LongestAnswer);
        options.ServerTools = false; // they would load an image model nobody agreed to
        foreach (var m in All) options.Models.Add(new HubModelOption(m.Name, m.Repo, m.File, m.Bytes, m.About));
    }
}
