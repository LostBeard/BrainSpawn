using BrainSpawn.Brain;

namespace BrainSpawn.Web.Chat;

/// <summary>Providers of models in a browser's private storage of this site, with the keys the user gave for them.</summary>
public sealed class BrowserProviders : IProviderStore
{
    readonly JsonFolder<Provider> _files = new("providers", BrainJson.Default.Provider);

    public async Task<List<Provider>> ListAsync() => [.. (await _files.ListAsync()).Select(Provider.Checked).OfType<Provider>().OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)];
    public Task SaveAsync(Provider provider) => _files.SaveAsync(provider.Id, provider);
    public Task DeleteAsync(string id) => _files.DeleteAsync(id);
}
