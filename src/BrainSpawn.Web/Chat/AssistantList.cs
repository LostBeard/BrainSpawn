using BrainSpawn.Brain;
using BrainSpawn.Hive;

namespace BrainSpawn.Web.Chat;

/// <summary>Assistants in a browser's private storage of this site.</summary>
public sealed class BrowserAssistants : IAssistantStore
{
    readonly JsonFolder<Assistant> _files = new("assistants", BrainJson.Default.Assistant);

    public event Action? Changed;

    public async Task<List<Assistant>> ListAsync() => [.. (await _files.ListAsync()).Select(Assistant.Checked).OfType<Assistant>()];

    public async Task SaveAsync(Assistant assistant)
    {
        await _files.SaveAsync(assistant.Id, assistant);
        Changed?.Invoke();
    }

    public async Task DeleteAsync(string id)
    {
        await _files.DeleteAsync(id);
        Changed?.Invoke();
    }
}

/// <summary>The assistants of this device, as the app shows them, and those the other devices of the hive lend.</summary>
public sealed class AssistantList(IAssistantStore store, IHive hive)
{
    Task? _loading;

    public event Action? Changed;

    /// <summary>Those of this device, in the order of their names.</summary>
    public IReadOnlyList<Assistant> All { get; private set; } = [];

    /// <summary>Those of the other devices, also of one that is not connected just now. They answer there, and cannot be changed from here.</summary>
    public IReadOnlyList<Assistant> Others { get; private set; } = [];

    public bool Loaded { get; private set; }

    /// <summary>Why they could not be listed. Then none is shown, and none is lost.</summary>
    public string? Problem { get; private set; }

    public Assistant? Find(string? id) => Own(id) ?? Others.FirstOrDefault(a => a.Id == id);
    public Assistant? Own(string? id) => id is null ? null : All.FirstOrDefault(a => a.Id == id);

    public Task LoadAsync() => _loading ??= LoadOnceAsync();

    /// <summary>One of them has learned something, and answers with it now.</summary>
    public async Task RefreshAsync()
    {
        if (!Loaded || Problem is not null) return;
        Show(await store.ListAsync());
        Changed?.Invoke();
    }

    async Task LoadOnceAsync()
    {
        hive.Changed += OnHive;
        OnHive();
        try { Show(await store.ListAsync()); }
        catch (Exception ex) { Problem = ex.Message; } // a private window may have no storage
        Loaded = true;
        Changed?.Invoke();
    }

    void OnHive()
    {
        List<Assistant> now = [.. hive.State.Devices.Where(d => !d.Me).SelectMany(d => (d.Offer?.Assistants ?? []).Select(a => Assistant.There(d.Id, d.Name, a.Id, a.Name, a.About, a.Color, a.Model, a.Thinks, a.TakesPictures, a.Forgets)))];
        if (now.SequenceEqual(Others)) return;
        Others = now;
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
