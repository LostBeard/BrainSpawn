using System.Collections.Concurrent;
using System.Runtime.Versioning;
using SpawnDev.AI.Server;
using SpawnDev.ILGPU.ML.GGUF;

namespace BrainSpawn.Brain;

/// <summary>Models that are on this computer without BrainSpawn: those of other programs, and those in a folder of the user's own. Which there are now, and what the start of each file says about it. The files are only ever read.</summary>
[UnsupportedOSPlatform("browser")]
sealed class OtherModels
{
    /// <summary>Whose the files in the user's own folder are.</summary>
    public const string Yours = "your folder";
    const int Fresh = 5000; // milliseconds: every request looks a model up, and the folders may be on a slow disk
    readonly Lock _lock = new();
    readonly ConcurrentDictionary<(string Path, long Bytes, DateTime Written, string Owner), Found?> _read = [];
    readonly Func<IReadOnlyList<LocalModel>> _find;
    readonly Func<string> _downloads;
    readonly Action<string> _log;
    IReadOnlyList<LocalModel>? _found;
    long _looked, _fresh;
    bool _wanted = true;
    string? _folder;
    int _inFolder;

    /// <param name="downloads">Where our own downloads are. They are no models of others, wherever that folder is.</param>
    public OtherModels(Func<IReadOnlyList<LocalModel>> find, Func<string> downloads, Action<string> log)
    {
        (_find, _downloads, _log) = (find, downloads, log);
        Provider = new(() => [.. All().Where(m => m.WhyNot is null).Select(m => m.File)]) { Fresh = TimeSpan.Zero }; // we keep the answer ourselves, so that the switch counts at once
    }

    /// <summary>Serves those that can chat to the engine. What other programs are offered works: a list with models that only fail would lead them astray.</summary>
    public LocalModelProvider Provider { get; }

    /// <summary>The user's switch for those of other programs.</summary>
    public bool Wanted
    {
        get => _wanted;
        set { lock (_lock) (_wanted, _found) = (value, null); }
    }

    /// <summary>The user's own folder with model files. Its subfolders count, too.</summary>
    public string? Folder
    {
        get => _folder;
        set { lock (_lock) (_folder, _found) = (value, null); }
    }

    /// <summary>How many model files are in it.</summary>
    public int InFolder { get { Look(); return _inFolder; } }

    IReadOnlyList<LocalModel> Look()
    {
        lock (_lock)
        {
            if (_found is null || Environment.TickCount64 - _looked > _fresh)
            {
                var (began, ours) = (Environment.TickCount64, Path.TrimEndingDirectorySeparator(_downloads()) + Path.DirectorySeparatorChar);
                var theirs = _wanted ? Try(_find) : [];
                IReadOnlyList<LocalModel> own = _folder is { } folder ? [.. Try(() => LocalModels.FindFolder(folder)).Where(m => !m.Path.StartsWith(ours, StringComparison.OrdinalIgnoreCase)).Select(m => m with { Owner = Yours })] : [];
                var known = theirs.Select(m => m.Path).ToHashSet(StringComparer.OrdinalIgnoreCase); // the folder of another program can lie in it
                (_found, _inFolder, _looked) = ([.. theirs, .. own.Where(m => !known.Contains(m.Path))], own.Count, Environment.TickCount64);
                _fresh = Math.Max(Fresh, 20 * (_looked - began)); // a folder can have a hundred thousand files
            }
            return _found;
        }

        IReadOnlyList<LocalModel> Try(Func<IReadOnlyList<LocalModel>> find)
        {
            try { return find(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log($"could not look for models of others: {ex.Message}"); return []; }
        }
    }

    /// <param name="WhyNot">Why the engine cannot run it, in words. Null when it can.</param>
    public sealed record Found(LocalModel File, ModelInfo Model, string? WhyNot);

    /// <summary>Those that are for chat, also when they do not run here. The first call reads the start of every file, later ones only of new files.</summary>
    public IReadOnlyList<Found> All() => [.. Look().DistinctBy(f => f.Name, StringComparer.OrdinalIgnoreCase).Select(Read).OfType<Found>()];

    public ModelInfo? Find(string name) => Provider.Find(name) is { } file ? Read(file)?.Model : null;

    Found? Read(LocalModel file) => _read.GetOrAdd((file.Path, file.SizeBytes, file.ModifiedUtc, file.Owner), _ =>
    {
        try
        {
            using var stream = file.OpenRead();
            var header = GGUFParser.ParseHeader(stream);
            // These turn text or pictures into numbers for a search. They have nothing to say.
            if (header.Architecture.Contains("bert", StringComparison.OrdinalIgnoreCase) || header.Architecture is "clip" or "t5encoder") return Left("This model turns text or pictures into numbers, for a search. It cannot chat.");
            var longest = header.ContextLength > 0 ? (int)Math.Min(header.ContextLength, int.MaxValue) : ModelCatalogue.ShortestChat;
            if (ModelKinds.InTheWay(GgufSupport.Of(header, file.SizeBytes)) is { } why)
            {
                _log($"{file.Path} ({file.Owner}) cannot be used: {why}");
                return new(file, About(0, longest, false), why);
            }
            return new(file, About((int)ModelRegistry.EstimateKvBytes(header, 1), longest) with { Thinks = ModelRegistry.CanThink(header), KnowsTools = ModelRegistry.KnowsTools(header) }, null);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log($"{file.Path} ({file.Owner}) cannot be used: {ex.Message}");
            return Left("This file is damaged, or it is not a model.");
        }

        // Of the user's own folder nothing is left out without a word: they know what is in it. What other programs keep is their business.
        Found? Left(string why) => file.Owner == Yours ? new(file, About(0, ModelCatalogue.ShortestChat, false), why) : null;

        ModelInfo About(int cache, int longest, bool runs = true) => new(file.Name, file.Name.StartsWith("hf.co/", StringComparison.OrdinalIgnoreCase) ? file.Name[6..] : file.Name,
            $"{(file.Owner == Yours ? $"In {Path.GetDirectoryName(file.Path)}" : $"Downloaded by {file.Owner}")}.{(runs ? $" BrainSpawn uses {(file.Parts.Count > 1 ? $"its {file.Parts.Count} files and leaves them as they are" : "that file and leaves it as it is")}." : "")}", file.SizeBytes, "", "", cache, longest);
    });
}
