using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace BrainSpawn.Brain;

/// <summary>A part of a data set on Hugging Face.</summary>
/// <param name="Name">"openai/gsm8k".</param>
/// <param name="Config">A data set can have several, for example one for each language.</param>
/// <param name="Split">Mostly "train" and "test".</param>
public sealed record HubPart(string Name, string Config, string Split, int Rows)
{
    /// <summary>What a person calls it.</summary>
    public string Title => Config is "default" or "main" ? Split : $"{Config}, {Split}";
}

/// <summary>Reads public data sets through Hugging Face's own service for looking at them, which works from a web page, too.</summary>
public static partial class HubData
{
    public const int MostRows = 10_000;
    const string Service = "https://datasets-server.huggingface.co/";
    const int AtOnce = 100; // it gives no more

    [GeneratedRegex(@"^(?:https?://(?:www\.)?huggingface\.co/)?(?:datasets/)?([\w.-]+(?:/[\w.-]+)?)(?:[/?#].*)?$")] private static partial Regex Address();

    /// <summary>The name in what the user typed or pasted, also from the address of its page. Null: there is none.</summary>
    public static string? NameIn(string? text) => Address().Match((text ?? "").Trim()) is { Success: true } m && !m.Groups[1].Value.Contains("..") ? m.Groups[1].Value : null;

    public static string PageOf(string name) => "https://huggingface.co/datasets/" + name;

    /// <summary>What it consists of. The first one to learn from comes first.</summary>
    /// <exception cref="IOException">It cannot be used. With a sentence.</exception>
    public static async Task<List<HubPart>> PartsAsync(HttpClient http, string name, int rows, CancellationToken stop = default)
    {
        using var read = await AskAsync(http, $"splits?dataset={Uri.EscapeDataString(name)}", stop);
        var all = new List<HubPart>();
        if (read.RootElement.TryGetProperty("splits", out var splits) && splits.ValueKind == JsonValueKind.Array)
            foreach (var one in splits.EnumerateArray()) all.Add(new(name, Text(one, "config"), Text(one, "split"), rows));
        return all.Count > 0 ? [.. all.OrderBy(p => p.Split == "train" ? 0 : 1)] : throw new IOException("It has no rows that can be read.");
    }

    /// <param name="progress">How many rows there are so far.</param>
    /// <exception cref="IOException">It cannot be used. With a sentence.</exception>
    public static async Task<RecipeSeed> ReadAsync(HttpClient http, HubPart part, Action<int> progress, CancellationToken stop = default)
    {
        var (rows, shortened) = (new RecipeSeed.Gathered(), 0);
        var wanted = Math.Clamp(part.Rows, 1, MostRows);
        for (var at = 0; at < wanted;)
        {
            using var read = await AskAsync(http, $"rows?dataset={Uri.EscapeDataString(part.Name)}&config={Uri.EscapeDataString(part.Config)}&split={Uri.EscapeDataString(part.Split)}&offset={at}&length={Math.Min(AtOnce, wanted - at)}", stop);
            if (at == 0 && read.RootElement.TryGetProperty("features", out var features) && features.ValueKind == JsonValueKind.Array)
                foreach (var one in features.EnumerateArray())
                    if (one.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.Object && Text(type, "_type") is "Image" or "Audio" or "Video" or "Pdf") rows.Without.Add(Text(one, "name"));
            var came = 0;
            if (read.RootElement.TryGetProperty("rows", out var some) && some.ValueKind == JsonValueKind.Array)
                foreach (var one in some.EnumerateArray())
                {
                    came++;
                    if (one.TryGetProperty("truncated_cells", out var cut) && cut.ValueKind == JsonValueKind.Array && cut.EnumerateArray().Any(c => !rows.Without.Contains(c.GetString() ?? ""))) shortened++; // half a text teaches the wrong thing
                    else if (one.TryGetProperty("row", out var row)) rows.Add(row);
                }
            if (came == 0) break;
            at += came;
            progress(rows.Count);
        }
        if (rows.Count > 0) return rows.Seed(part.Name, false);
        throw new IOException(shortened > 0 ? "Its texts are too long to be read this way." : "It has no texts that can be used.");
    }

    static string Text(JsonElement of, string name) => of.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : "";

    static async Task<JsonDocument> AskAsync(HttpClient http, string what, CancellationToken stop)
    {
        try
        {
            using var answer = await http.GetAsync(Service + what, stop);
            if (!answer.IsSuccessStatusCode)
                throw new IOException(answer.StatusCode switch
                {
                    HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound => "Hugging Face has no public data set with this name. Some can only be read with an account.",
                    HttpStatusCode.TooManyRequests => "Hugging Face is asking for a break. Try again in a few minutes.",
                    _ => $"Hugging Face can't show the rows of this data set right now ({(int)answer.StatusCode}). Try again later, or download it and choose the file.",
                });
            return JsonDocument.Parse(await answer.Content.ReadAsStringAsync(stop));
        }
        catch (HttpRequestException ex) { throw new IOException("Hugging Face couldn't be reached. Check your internet connection.", ex); }
        catch (JsonException ex) { throw new IOException("Hugging Face sent something that can't be read. Try again later.", ex); }
    }
}
