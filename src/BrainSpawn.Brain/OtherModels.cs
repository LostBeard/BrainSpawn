using System.Collections.Concurrent;
using System.Runtime.Versioning;
using SpawnDev.AI.Server;
using SpawnDev.ILGPU.ML.GGUF;

namespace BrainSpawn.Brain;

/// <summary>Models that other programs keep on this computer: which there are now, and what the start of each file says about it. The files are only ever read.</summary>
[UnsupportedOSPlatform("browser")]
sealed class OtherModels
{
    static readonly TimeSpan Fresh = TimeSpan.FromSeconds(5); // every request looks a model up, and the folders may be on a slow disk
    readonly Lock _lock = new();
    readonly ConcurrentDictionary<(string Path, long Bytes, DateTime Written), ModelInfo?> _read = [];
    readonly Func<IReadOnlyList<LocalModel>> _find;
    readonly Action<string> _log;
    IReadOnlyList<LocalModel>? _found;
    long _looked;
    bool _wanted = true;

    public OtherModels(Func<IReadOnlyList<LocalModel>> find, Action<string> log)
    {
        (_find, _log) = (find, log);
        Provider = new(() => [.. All().Select(m => m.File)]) { Fresh = TimeSpan.Zero }; // we keep the answer ourselves, so that the switch counts at once
    }

    /// <summary>Serves those that can chat to the engine. What other programs are offered works: a list with models that only fail would lead them astray.</summary>
    public LocalModelProvider Provider { get; }

    /// <summary>The user's switch.</summary>
    public bool Wanted
    {
        get => _wanted;
        set { lock (_lock) (_wanted, _found) = (value, null); }
    }

    IReadOnlyList<LocalModel> Look()
    {
        lock (_lock)
        {
            if (!_wanted) return [];
            if (_found is null || Environment.TickCount64 - _looked > Fresh.TotalMilliseconds)
            {
                try { _found = _find(); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log($"could not look for models of other programs: {ex.Message}"); _found = []; }
                _looked = Environment.TickCount64;
            }
            return _found;
        }
    }

    /// <summary>Those that can chat. The first call reads the start of every file, later ones only of new files.</summary>
    public IReadOnlyList<(LocalModel File, ModelInfo Model)> All() =>
        [.. Look().DistinctBy(f => f.Name, StringComparer.OrdinalIgnoreCase).Select(f => (f, Read(f))).Where(m => m.Item2 is not null).Select(m => (m.f, m.Item2!))];

    public ModelInfo? Find(string name) => Provider.Find(name) is { } file ? Read(file) : null;

    ModelInfo? Read(LocalModel file) => _read.GetOrAdd((file.Path, file.SizeBytes, file.ModifiedUtc), _ =>
    {
        try
        {
            using var stream = new FileStream(file.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var header = GGUFParser.ParseHeader(stream);
            // These turn text or pictures into numbers for a search. They have nothing to say.
            if (header.Architecture.Contains("bert", StringComparison.OrdinalIgnoreCase) || header.Architecture is "clip" or "t5encoder") return null;
            var longest = header.ContextLength > 0 ? (int)Math.Min(header.ContextLength, int.MaxValue) : ModelCatalogue.ShortestChat;
            return new(file.Name, file.Name.StartsWith("hf.co/", StringComparison.OrdinalIgnoreCase) ? file.Name[6..] : file.Name, $"Downloaded by {file.Owner}. BrainSpawn uses that file and leaves it as it is.",
                file.SizeBytes, "", "", (int)ModelRegistry.EstimateKvBytes(header, 1), longest, Thinks: ModelRegistry.CanThink(header), KnowsTools: ModelRegistry.KnowsTools(header));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log($"{file.Path} ({file.Owner}) cannot be used: {ex.Message}");
            return null;
        }
    });
}
