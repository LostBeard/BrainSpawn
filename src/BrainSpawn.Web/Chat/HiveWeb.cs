using System.Text.Json;
using BrainSpawn.Brain;
using BrainSpawn.Hive;

namespace BrainSpawn.Web.Chat;

/// <summary>
/// What a page in a browser cannot do itself: a website has to allow being read by another one, and most do not. A desktop app in the user's hive does it instead, if it shares its
/// assistants. It also searches with the service that was chosen there, unless one was chosen here.
/// </summary>
/// <param name="hive">Only asked for when it is used: the hive itself needs the tools, and these are among them.</param>
/// <param name="own">The search of this browser.</param>
public sealed class HiveWeb(Func<IHive> hive, IWebSearch own) : IWebPages, IWebSearch
{
    HiveDevice? For(string tool) => hive().State.Devices.Find(d => d is { Me: false, Here: true } && d.Offer?.Looks?.Contains(tool) == true);

    bool IWebPages.Works => For(WebPage.Name) is not null;
    string? IWebPages.Through => For(WebPage.Name)?.Name;
    public Task<ToolResult> ReadAsync(string address, string lookingFor, CancellationToken stop) => AskAsync(WebPage.Name, new() { ["address"] = address, ["looking_for"] = lookingFor }, stop);

    public Task<SearchSettings> SettingsAsync() => own.SettingsAsync();
    public Task SaveAsync(SearchSettings settings) => own.SaveAsync(settings);
    public async Task<(bool Works, string? Through)> WhoAsync() => await own.WhoAsync() is { Works: true } here ? here : For(WebSearch.Name) is { } other ? (true, other.Name) : (false, null);
    public async Task<ToolResult> SearchAsync(string query, CancellationToken stop) =>
        (await own.WhoAsync()).Works || For(WebSearch.Name) is null ? await own.SearchAsync(query, stop) : await AskAsync(WebSearch.Name, new() { ["query"] = query }, stop);

    async Task<ToolResult> AskAsync(string tool, Dictionary<string, string> what, CancellationToken stop)
    {
        if (For(tool) is not { } device) return new("The device that did this for this browser is not connected now.", Failed: true);
        using var words = new MemoryStream();
        using (var json = new Utf8JsonWriter(words))
        {
            json.WriteStartObject();
            foreach (var (name, value) in what) json.WriteString(name, value);
            json.WriteEndObject();
        }
        ToolResult? result = null;
        string? wrong = null;
        try
        {
            await hive().AskAsync(device.Id, "POST", AssistantDesk.Look, JsonSerializer.Serialize(new(tool, System.Text.Encoding.UTF8.GetString(words.ToArray())), BrainJson.Default.ToolCall), line =>
            {
                try
                {
                    using var json = JsonDocument.Parse(line);
                    if (json.RootElement.TryGetProperty("error", out var error)) wrong = error.ToString();
                    else result = json.RootElement.Deserialize(BrainJson.Default.ToolResult);
                }
                catch (JsonException ex) { wrong = ex.Message; } // not in the hands of whoever delivers the lines
            }, stop);
        }
        catch (IOException ex) { wrong = ex.Message; }
        stop.ThrowIfCancellationRequested();
        return result ?? new($"{device.Name} could not do it. {wrong}".TrimEnd(), Failed: true);
    }
}
