using SpawnDev.AI.Server;

namespace BrainSpawn.Brain;

/// <summary>A model BrainSpawn offers.</summary>
/// <param name="Bytes">The exact size of the file it downloads.</param>
/// <param name="LongestAnswer">In tokens, about three quarters of a word each.</param>
public sealed record ModelInfo(string Name, string Title, string About, long Bytes, string Repo, string File, int LongestAnswer = 1024)
{
    public string Size => InWords(Bytes);

    /// <summary>About what it takes in memory: the file, and what it keeps of the longest chat. Measured with Qwen3 0.6B: 1.1 GB.</summary>
    public long Memory => Bytes + Math.Min(Bytes, 450_000_000);

    public static string InWords(long bytes) => bytes >= 1_000_000_000 ? $"{bytes / 1e9:0.0} GB" : bytes >= 1_000_000 ? $"{bytes / 1e6:0} MB" : $"{bytes / 1e3:0} KB";
}

/// <summary>The models to choose from. The page shows this list, and the engine serves it, in a worker of the page or in the desktop app.</summary>
public static class ModelCatalogue
{
    public static readonly IReadOnlyList<ModelInfo> All =
    [
        new("qwen3:0.6b-q8_0", "Qwen3 0.6B", "Small and modern. A good first model for most devices.", 639_446_688, "Qwen/Qwen3-0.6B-GGUF", "Qwen3-0.6B-Q8_0.gguf"),
        new("smollm2:360m-instruct-q8_0", "SmolLM2 360M", "Tiny and quick. Loses the thread in longer chats.", 386_404_992, "HuggingFaceTB/SmolLM2-360M-Instruct-GGUF", "smollm2-360m-instruct-q8_0.gguf"),
        new("qwen3:1.7b-q8_0", "Qwen3 1.7B", "Clearly better answers. Needs a device with about 4 GB of graphics memory.", 1_834_426_016, "Qwen/Qwen3-1.7B-GGUF", "Qwen3-1.7B-Q8_0.gguf"),
        new("qwen3:4b-q4_k_m", "Qwen3 4B", "The most capable here. For a PC with a strong graphics card.", 2_497_280_256, "Qwen/Qwen3-4B-GGUF", "Qwen3-4B-Q4_K_M.gguf"),
        new("tinystories:260k", "Story toy", "A 1 MB toy that only babbles children's stories. It shows whether chat works on this device.", 1_185_376, "ggml-org/models", "tinyllamas/stories260K.gguf", LongestAnswer: 120),
    ];

    /// <summary>In tokens: how much of a chat a model sees, its answer included.</summary>
    public const int LongestChat = 4096;

    public static ModelInfo Default => All[0];
    public static ModelInfo ForLargeDevices => All[2];
    public static ModelInfo? Find(string? name) => All.FirstOrDefault(m => m.Name == name);

    public static void Register(AiWorkerServerOptions options)
    {
        options.MaxSeqLen = LongestChat;
        options.ServerTools = false; // they would load an image model nobody agreed to
        foreach (var m in All) options.Models.Add(new HubModelOption(m.Name, m.Repo, m.File, m.Bytes, m.About));
    }
}
