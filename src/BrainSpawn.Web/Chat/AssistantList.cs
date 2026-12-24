using BrainSpawn.Brain;

namespace BrainSpawn.Web.Chat;

/// <summary>Assistants in a browser's private storage of this site.</summary>
public sealed class BrowserAssistants : IAssistantStore
{
    readonly JsonFolder<Assistant> _files = new("assistants", BrainJson.Default.Assistant);

    public async Task<List<Assistant>> ListAsync() => [.. (await _files.ListAsync()).Select(Assistant.Checked).OfType<Assistant>()];
    public Task SaveAsync(Assistant assistant) => _files.SaveAsync(assistant.Id, assistant);
    public Task DeleteAsync(string id) => _files.DeleteAsync(id);
}

/// <summary>The assistants of this device, as the app shows them.</summary>
public sealed class AssistantList(IAssistantStore store)
{
    Task? _loading;

    public event Action? Changed;

    /// <summary>In the order of their names.</summary>
    public IReadOnlyList<Assistant> All { get; private set; } = [];

    public bool Loaded { get; private set; }

    /// <summary>Why they could not be listed. Then none is shown, and none is lost.</summary>
    public string? Problem { get; private set; }

    public Assistant? Find(string? id) => id is null ? null : All.FirstOrDefault(a => a.Id == id);

    public Task LoadAsync() => _loading ??= LoadOnceAsync();

    async Task LoadOnceAsync()
    {
        try { Show(await store.ListAsync()); }
        catch (Exception ex) { Problem = ex.Message; } // a private window may have no storage
        Loaded = true;
        Changed?.Invoke();
    }

    public async Task SaveAsync(Assistant assistant)
    {
        var good = Assistant.Checked(assistant with { Updated = DateTime.UtcNow }) ?? throw new ArgumentException("An assistant needs a name.");
        await store.SaveAsync(good);
        Show(All.Where(a => a.Id != good.Id).Append(good));
        Changed?.Invoke();
    }

    /// <summary>Chats with it stay. They go on with the model chosen for chats.</summary>
    public async Task DeleteAsync(Assistant assistant)
    {
        await store.DeleteAsync(assistant.Id);
        Show(All.Where(a => a.Id != assistant.Id));
        Changed?.Invoke();
    }

    void Show(IEnumerable<Assistant> all) => All = [.. all.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)];
}
