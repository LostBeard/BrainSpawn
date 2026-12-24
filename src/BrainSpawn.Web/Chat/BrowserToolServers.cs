using BrainSpawn.Brain;

namespace BrainSpawn.Web.Chat;

/// <summary>Servers with tools in a browser's private storage of this site, with the keys the user gave for them.</summary>
public sealed class BrowserToolServers : IToolServerStore
{
    readonly JsonFolder<ToolServer> _files = new("tools", BrainJson.Default.ToolServer);

    public async Task<List<ToolServer>> ListAsync() => [.. (await _files.ListAsync()).Select(ToolServer.Checked).OfType<ToolServer>().OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase)];
    public Task SaveAsync(ToolServer server) => _files.SaveAsync(server.Id, server);
    public Task DeleteAsync(string id) => _files.DeleteAsync(id);
}
