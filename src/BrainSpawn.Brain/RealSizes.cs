using System.Text.Json;

namespace BrainSpawn.Brain;

/// <summary>What a model took when it was loaded.</summary>
/// <param name="Bytes">All of it, with the memory for its chat.</param>
/// <param name="Chat">How long that chat could get, in tokens.</param>
/// <param name="File">The size of the model's file then. With another one the figure is void.</param>
public sealed record RealSize(long Bytes, int Chat, long File);

/// <summary>What models really took on a chip, kept in a file. Before a model has been loaded there are only estimates.</summary>
/// <param name="file">Null: only as long as the program runs.</param>
public sealed class RealSizes
{
    readonly Lock _lock = new();
    readonly string? _file;
    readonly Action<string> _log;
    volatile IReadOnlyDictionary<string, RealSize> _all = new Dictionary<string, RealSize>();

    public RealSizes(string? file, Action<string> log)
    {
        (_file, _log) = (file, log);
        if (file is null || !File.Exists(file)) return;
        try { _all = JsonSerializer.Deserialize(File.ReadAllText(file), BrainJson.Default.DictionaryStringRealSize) ?? []; }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { log($"what models took could not be read, so it is measured again: {ex.Message}"); }
    }

    static string KeyOf(string model, string chip) => model.ToLowerInvariant() + " on " + chip;

    /// <summary>What the model needs there with a chat of so many tokens, from what it took before. Null: it has not been loaded there yet.</summary>
    public long? With(ModelInfo model, string chip, int chat) => _all.GetValueOrDefault(KeyOf(model.Name, chip)) is { } real && real.File == model.Bytes
        ? Math.Max(0, real.Bytes - (long)model.CachePerToken * Math.Max(0, real.Chat - Math.Min(chat, model.LongestChat))) : null;

    /// <summary>Remembers what it takes now. Differences of a few percent are not worth writing.</summary>
    public void Note(ModelInfo model, string chip, long bytes, int chat)
    {
        if (bytes <= 0) return;
        lock (_lock)
        {
            var key = KeyOf(model.Name, chip);
            if (_all.GetValueOrDefault(key) is { } known && known.File == model.Bytes && known.Chat == chat && Math.Abs(known.Bytes - bytes) <= known.Bytes / 50) return;
            var all = new Dictionary<string, RealSize>(_all) { [key] = new(bytes, chat, model.Bytes) };
            _all = all;
            if (_file is null) return;
            try { WholeFile.Write(_file, JsonSerializer.SerializeToUtf8Bytes(all, BrainJson.Default.DictionaryStringRealSize)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log($"what {model.Name} takes could not be saved: {ex.Message}"); } // an answer must not fail for this
        }
    }
}
