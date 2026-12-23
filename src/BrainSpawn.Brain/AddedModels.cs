using System.Text.Json;

namespace BrainSpawn.Brain;

/// <summary>The models the user has added to ours, kept in a file.</summary>
/// <param name="file">Null: only as long as the program runs.</param>
sealed class AddedModels
{
    readonly Lock _lock = new();
    readonly string? _file;
    volatile IReadOnlyList<ModelInfo> _all = [];

    public AddedModels(string? file, Action<string> log)
    {
        _file = file;
        if (file is null || !File.Exists(file)) return;
        try { _all = JsonSerializer.Deserialize(File.ReadAllText(file), BrainJson.Default.ListModelInfo) ?? []; }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) 
        {
            log($"the list of added models could not be read: {ex.Message}");
            File.Copy(file, file + ".damaged", overwrite: true); // it may hold something the user wants back
        }
    }

    public IReadOnlyList<ModelInfo> All => _all;

    public ModelInfo? Find(string name) => _all.FirstOrDefault(m => string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Adds it, or replaces the one of that name.</summary>
    public void Put(ModelInfo model) => Change(all => [.. all.Where(m => !string.Equals(m.Name, model.Name, StringComparison.OrdinalIgnoreCase)), model]);

    public void Remove(string name) => Change(all => [.. all.Where(m => !string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase))]);

    void Change(Func<IReadOnlyList<ModelInfo>, List<ModelInfo>> change)
    {
        lock (_lock)
        {
            var all = change(_all);
            _all = all;
            if (_file is null) return;
            File.WriteAllText(_file + ".new", JsonSerializer.Serialize(all, BrainJson.Default.ListModelInfo));
            File.Move(_file + ".new", _file, overwrite: true); // whole or not at all
        }
    }
}
