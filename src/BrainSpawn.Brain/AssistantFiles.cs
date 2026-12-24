namespace BrainSpawn.Brain;

/// <summary>Assistants in a folder, a JSON file each.</summary>
public sealed class AssistantFiles(string folder, Action<string> log) : IAssistantStore
{
    readonly JsonFiles<Assistant> _files = new(folder, BrainJson.Default.Assistant, a => a.Id, Assistant.Checked, log);

    public event Action? Changed;

    public async Task<List<Assistant>> ListAsync() => [.. (await _files.ListAsync()).OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)];

    /// <summary>Throws an <see cref="ArgumentException"/> when it is no assistant.</summary>
    public async Task SaveAsync(Assistant assistant)
    {
        await _files.SaveAsync(Assistant.Checked(assistant) ?? throw new ArgumentException("An assistant needs an id and a name."));
        Changed?.Invoke();
    }

    public async Task DeleteAsync(string id)
    {
        if (!Assistant.IsId(id)) return;
        await _files.DeleteAsync(id);
        Changed?.Invoke();
    }
}

/// <summary>Servers with tools in a folder, a JSON file each.</summary>
public sealed class ToolServerFiles(string folder, Action<string> log) : IToolServerStore
{
    readonly JsonFiles<ToolServer> _files = new(folder, BrainJson.Default.ToolServer, s => s.Id, ToolServer.Checked, log);

    public async Task<List<ToolServer>> ListAsync() => [.. (await _files.ListAsync()).OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase)];
    public Task SaveAsync(ToolServer server) => _files.SaveAsync(ToolServer.Checked(server) ?? throw new ArgumentException("A server needs an id, a name, and an address or a program."));
    public Task DeleteAsync(string id) => ToolServer.IsId(id) ? _files.DeleteAsync(id) : Task.CompletedTask;
}
