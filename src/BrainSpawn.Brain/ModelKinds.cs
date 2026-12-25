namespace BrainSpawn.Brain;

/// <summary>Whether BrainSpawn's engine can run a model.</summary>
public enum Works
{
    /// <summary>Models of this kind and size have given right answers.</summary>
    Checked,

    /// <summary>The engine knows the kind, but nobody has tried one of this size.</summary>
    Untried,

    /// <summary>The engine does not know the kind. It would load it all the same, and the answers could be nonsense. So it is not offered.</summary>
    No,
}

/// <summary>Whether a model has room in the memory of a device.</summary>
public enum Fit
{
    /// <summary>A browser does not say how much memory the graphics chip has.</summary>
    Unknown,
    Well,

    /// <summary>With short chats only.</summary>
    Tight,
    No,
}

public static class ModelKinds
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
        "lfm2" => parameters is > 1_000_000_000 and < 1_500_000_000 ? Works.Checked : Works.Untried,
        "gemma4" => parameters is > 10_000_000_000 and < 14_000_000_000 ? Works.Checked : Works.No, // the 12B; the small ones need the next version of the engine, and the large ones are mixtures of experts
        "mistral" or "mistral3" => Works.Untried,
        _ => Works.No,
    };

    /// <param name="memory">Of the device, as much of it as models may take. 0: unknown.</param>
    public static Fit In(this ModelInfo model, long memory) => Of(model.MemoryWith(ModelCatalogue.ShortestChat), model.MemoryWith(ModelCatalogue.ShortestChat * 2), memory);

    /// <summary>Before its files are looked at: as it would be in the usual 4 bits.</summary>
    public static Fit Guess(long parameters, long memory)
    {
        if (parameters <= 0) return Fit.Unknown;
        var bytes = parameters * 61 / 100;
        var (model, chat) = (bytes + Math.Min(bytes, 110_000_000), Math.Min(bytes, 600_000_000)); // a chat of 4,096 tokens takes 470 to 670 MB, with 0.6 to 8 billion parameters
        return Of(model + chat, model + chat * 2, memory);
    }

    static Fit Of(long atLeast, long well, long memory) => memory <= 0 ? Fit.Unknown : atLeast > memory ? Fit.No : well <= memory * 0.82 ? Fit.Well : Fit.Tight; // as the length of a chat is chosen: 70 % of a chip's memory by itself, 85 % at most
}
