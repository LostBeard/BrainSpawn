using System.Net;
using System.Text.RegularExpressions;
using BrainSpawn.Brain;
using SpawnDev.AI.Server;
using SpawnDev.ILGPU.ML.GGUF;
using SpawnDev.ILGPU.ML.Kernels;

namespace BrainSpawn.Web.Brain;

/// <summary>Searches Hugging Face when the user asks for it, and keeps what was found while they look at other pages.</summary>
public sealed partial class HubSearch(HttpClient http, BrainClient brain)
{
    readonly HuggingFaceModels _hub = new(http);
    CancellationTokenSource _stop = new();

    public event Action? Changed;

    public string Words { get; set; } = "";

    /// <summary>What was searched for last. Null: nothing is shown.</summary>
    public string? Searched { get; private set; }
    public bool Busy { get; private set; }
    public string? Error { get; private set; }
    public IReadOnlyList<HubRepo> Found { get; private set; } = [];

    /// <summary>How many more there were that do something else than chat.</summary>
    public int LeftOut { get; private set; }

    public async Task SearchAsync()
    {
        if (string.IsNullOrWhiteSpace(Words)) { Close(); return; }
        var stop = Again();
        (Searched, Busy, Error, Found, LeftOut) = (Words.Trim(), true, null, [], 0);
        Changed?.Invoke();
        try
        {
            var all = await _hub.SearchAsync(Searched, 40, stop);
            var chat = all.Where(Chats).ToList();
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

    /// <summary>The kinds that the fast engine runs. Others may work on the slow one, and nobody has tried most of them.</summary>
    public static bool IsKnown(HubRepo repo) => repo.Architecture is "qwen2" or "qwen3" or "llama";

    /// <summary>The files of a repository that can be read here, the smallest first, and how many cannot.</summary>
    public async Task<(IReadOnlyList<ModelInfo> Models, int Unreadable)> FilesAsync(HubRepo repo)
    {
        try
        {
            var files = await _hub.FilesAsync(repo.Id);
            var readable = files.Where(f => IsReadable(f.Quantization)).ToList();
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

    /// <summary>Whether the engine reads what a file of this name holds. The library is asked, because newer versions read more.</summary>
    static bool IsReadable(string quantization)
    {
        if (quantization == "F32") return true; // the other engine's
        var name = Mix().Replace(quantization, "");
        // Files of the K kind keep some of their parts in more bits: Q4_K_S has some in Q5_K, all of them their last one in Q6_K.
        string[] parts = name is "Q4_K" ? quantization is "Q4_K" or "Q4_K_M" ? [name, "Q6_K"] : [name, "Q5_K", "Q6_K"] : name is "Q5_K" ? [name, "Q6_K"] : [name];
        return parts.All(p => Enum.TryParse<GGMLType>(p, out var type) && FusedDequantMatMul.Accepts(type));
    }

    [GeneratedRegex("(?<=_K)_(XS|S|M|L|XL)$")]
    private static partial Regex Mix();

    /// <summary>The one to take without thinking: of small models the one with 8 bits, which cost little there and answer better, otherwise the usual 4 bits.</summary>
    public ModelInfo? Best(IReadOnlyList<ModelInfo> files)
    {
        ModelInfo? Of(string quantization) => files.FirstOrDefault(m => m.File.Contains(quantization, StringComparison.OrdinalIgnoreCase) && !brain.TooLargeThere(m));
        return Of("Q8_0") is { Bytes: < 1_000_000_000 } small ? small : Of("Q4_K_M");
    }
}
