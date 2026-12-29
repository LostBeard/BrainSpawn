using BrainSpawn.Web.Services;

namespace BrainSpawn.Web.Brain;

/// <summary>The models that the user has given a star. They come first wherever a model is chosen.</summary>
public sealed class Favorites(LocalStore store)
{
    const string Key = "brainspawn.models.favorites";

    HashSet<string>? _names;
    HashSet<string> Names => _names ??= Read();

    HashSet<string> Read() => [.. (store.Get(Key) ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries)];

    public event Action? Changed;

    public bool Has(string model) => Names.Contains(model);

    public void Toggle(string model)
    {
        var names = Read(); // another tab may have changed them
        if (Has(model)) names.Remove(model); else names.Add(model);
        _names = names;
        store.Set(Key, names.Count == 0 ? null : string.Join('\n', names));
        Changed?.Invoke();
    }
}
