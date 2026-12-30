using System.Text.Json;
using BrainSpawn.Brain;
using BrainSpawn.Web.Services;

namespace BrainSpawn.Web.Chat;

/// <summary>Who searches the web for the user, kept by this browser. The key is in it, so it is not among what a backup has.</summary>
public sealed class BrowserSearch(LocalStore store) : ISearchStore
{
    const string Key = "brainspawn.search";

    public Task<SearchSettings> ReadAsync()
    {
        try { return Task.FromResult(SearchSettings.Checked(store.Get(Key) is { } text ? JsonSerializer.Deserialize(text, BrainJson.Default.SearchSettings) : null)); }
        catch (JsonException) { return Task.FromResult(new SearchSettings()); }
    }

    public Task WriteAsync(SearchSettings settings) =>
        store.Set(Key, settings.Service == SearchService.None ? null : JsonSerializer.Serialize(settings, BrainJson.Default.SearchSettings)) ? Task.CompletedTask : throw new IOException("This browser doesn't let the page keep anything.");
}
