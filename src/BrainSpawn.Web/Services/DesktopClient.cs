using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using SpawnDev.SpawnJS;
using SpawnDev.SpawnJS.JSObjects;

namespace BrainSpawn.Web.Services;

// The same shapes as BrainSpawn.Server's IDesktopHost.cs.
public sealed record DesktopState(string Version, bool Installed, bool StartWithWindows, bool CloseToTray, bool AutoUpdate, UpdateState Update);
public sealed record UpdateState(string Status, string? Version = null, int Percent = 0, string? Error = null);
public sealed record DesktopLink(string Url);
public sealed record DesktopChange(bool? StartWithWindows = null, bool? CloseToTray = null, bool? AutoUpdate = null);

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(DesktopState))]
[JsonSerializable(typeof(DesktopChange))]
[JsonSerializable(typeof(DesktopLink))]
sealed partial class DesktopJson : JsonSerializerContext;

/// <summary>The desktop app around this page, when there is one. Its server says so in the page's own HTML (a meta line), so a website visitor's browser asks nothing.</summary>
public sealed class DesktopClient : IDisposable
{
    readonly HttpClient _http;

    public DesktopClient(SpawnJSRuntime js)
    {
        _http = new HttpClient { BaseAddress = new Uri(js.AppBaseUri) };
        if (!js.IsWindow) return;
        using var document = js.Get<Document>("document");
        using var meta = document.QuerySelector("meta[name=brainspawn-host]");
        Available = meta?.GetAttribute("content") == "desktop";
    }

    public bool Available { get; }

    public Task<DesktopState?> GetAsync() => _http.GetFromJsonAsync("brain/desktop", DesktopJson.Default.DesktopState);

    public async Task<DesktopState?> ChangeAsync(DesktopChange change)
    {
        using var response = await _http.PostAsJsonAsync("brain/desktop", change, DesktopJson.Default.DesktopChange);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync(DesktopJson.Default.DesktopState);
    }

    public async Task<DesktopState?> CheckForUpdatesAsync()
    {
        using var response = await _http.PostAsync("brain/desktop/check", null);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync(DesktopJson.Default.DesktopState);
    }

    public async Task RestartToUpdateAsync()
    {
        using var response = await _http.PostAsync("brain/desktop/restart", null);
        response.EnsureSuccessStatusCode();
    }

    /// <summary>Opens a website in the user's own browser.</summary>
    public async Task OpenLinkAsync(string url)
    {
        using var response = await _http.PostAsJsonAsync("brain/desktop/link", new DesktopLink(url), DesktopJson.Default.DesktopLink);
        response.EnsureSuccessStatusCode();
    }

    public void Dispose() => _http.Dispose();
}
