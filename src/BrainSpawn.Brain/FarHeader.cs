using System.Text.Json;
using SpawnDev.ILGPU.ML.GGUF;
using SpawnDev.ILGPU.ML.Hub;

namespace BrainSpawn.Brain;

/// <summary>The whole header of a model on Hugging Face. A few megabytes are read for it, and none of the model itself.</summary>
public static class FarHeader
{
    /// <param name="file">Of a model in several files the first one.</param>
    public static async Task<GGUFModel> ReadAsync(HttpClient http, string repo, string file, CancellationToken stop = default)
    {
        static string Address(string path) => string.Join('/', path.Split('/').Select(Uri.EscapeDataString));
        var folder = file.LastIndexOf('/') is > 0 and var end ? "/" + Address(file[..end]) : "";
        using var tree = JsonDocument.Parse(await http.GetStringAsync($"https://huggingface.co/api/models/{repo}/tree/main{folder}", stop));
        var sizes = tree.RootElement.EnumerateArray().Where(f => f.GetProperty("type").GetString() == "file").ToDictionary(f => f.GetProperty("path").GetString()!, f => f.GetProperty("size").GetInt64());
        await using var all = await GGUFSplitStream.OpenAsync(file, name => sizes.TryGetValue(name, out var size)
            ? Task.FromResult<Stream>(new BufferedStream(new HttpRangeStream(http, $"https://huggingface.co/{repo}/resolve/main/{Address(name)}", size), 1 << 20)) // it is read number by number, and each read would be a request
            : throw new FileNotFoundException($"{repo} has no file {name}."));
        return await GGUFParser.ParseHeaderAsync(all, stop);
    }
}
