using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using BrainSpawn.Brain;
using BrainSpawn.Web.Brain;
using SpawnDev.AI.Server;
using SpawnDev.ILGPU.ML.GGUF;
using SpawnDev.ILGPU.ML.Hub;
using SpawnDev.SpawnJS;
using SpawnDev.SpawnJS.JSObjects;

namespace BrainSpawn.Web.Services;

/// <summary>
/// Models that are on the computer already, for the website: the user chooses a folder (of Ollama, Unsloth, LM Studio, or any other) or single files, and the models are read where they are, without a
/// download and without a copy. Chrome and Edge can do it. Nothing is ever written there, and what the files are called stays on this computer.
/// </summary>
public sealed partial class LocalFiles(SpawnJSRuntime js, HubModelSource source, WorkerEngine engine, BrainClient brain)
{
    /// <param name="Added">The models that are on the list now.</param>
    /// <param name="Left">Those that cannot be used, and why.</param>
    /// <param name="Above">The folder is one model of Hugging Face's cache, whose files are in the folder above it.</param>
    public sealed record Outcome(List<string> Added, List<(string Name, string Why)> Left, int Files, bool Above = false);

    public bool CanChoose { get { using var window = js.Get<Window>("window"); return window.ShowDirectoryPickerSupported(); } }

    /// <summary>Asks the user for a folder. Null: they chose none.</summary>
    public async Task<Outcome?> ChooseFolderAsync(Action<string> report)
    {
        FileSystemDirectoryHandle folder;
        try
        {
            using var window = js.Get<Window>("window");
            folder = await window.ShowDirectoryPicker(new ShowDirectoryPickerOptions { Id = "models", Mode = "read" });
        }
        catch (Exception ex) when (Closed(ex)) { return null; }
        var all = new Dictionary<string, FileSystemFileHandle>(StringComparer.Ordinal);
        try
        {
            var name = folder.Name;
            using (folder) await WalkAsync(folder, "", all, () => report($"Looking through the folder: {all.Count:N0} files"));
            return await TakeAsync(name, all, report);
        }
        finally { foreach (var file in all.Values) file.Dispose(); }
    }

    /// <summary>Asks the user for files: all parts of a model, or several models at once. Chrome allows files in the Downloads folder, and not the folder itself.</summary>
    public async Task<Outcome?> ChooseFilesAsync(Action<string> report)
    {
        var all = new Dictionary<string, FileSystemFileHandle>(StringComparer.Ordinal);
        try
        {
            using var window = js.Get<Window>("window");
            foreach (var file in await window.ShowOpenFilePicker(new ShowOpenFilePickerOptions { Id = "model-files", Multiple = true })) all[file.Name] = file;
        }
        catch (Exception ex) when (Closed(ex)) { return null; }
        try { return await TakeAsync(null, all, report); }
        finally { foreach (var file in all.Values) file.Dispose(); }
    }

    static bool Closed(Exception ex) => ex.ToString().Contains("AbortError", StringComparison.Ordinal);

    static async Task WalkAsync(FileSystemDirectoryHandle folder, string path, Dictionary<string, FileSystemFileHandle> all, Action report)
    {
        foreach (var entry in await folder.ValuesList())
        {
            if (entry.Kind == "file")
            {
                all[path + entry.Name] = entry.ToFileSystemFileHandle(true);
                if (all.Count % 100 == 0) report();
            }
            else
            {
                var name = entry.Name;
                using var below = entry.ToFileSystemDirectoryHandle(true);
                await WalkAsync(below, path + name + "/", all, report);
            }
        }
    }

    async Task<Outcome> TakeAsync(string? folder, Dictionary<string, FileSystemFileHandle> all, Action<string> report)
    {
        report("Looking for models");
        var files = new List<ChosenFile>();
        foreach (var (path, handle) in all)
            try
            {
                using var file = await handle.GetFile();
                files.Add(new(path, file.Size, DateTimeOffset.FromUnixTimeMilliseconds(file.LastModified).UtcDateTime));
            }
            catch (Exception ex) { Console.WriteLine($"[models] a file of the chosen folder can't be read: {ex.Message}"); } // in use, or a link to nowhere
        var found = await LocalModels.FindInAsync(folder ?? "files", files, async (file, stop) =>
        {
            using var open = await all[file.Path].GetFile();
            using var bytes = await open.ArrayBuffer();
            return bytes.ReadBytes();
        }, default, async (file, offset, count, stop) => // Hugging Face's cache on Linux and macOS is made of links, which a page does not see: then the files themselves say what they are
        {
            using var open = await all[file.Path].GetFile();
            using var part = open.Slice(offset, offset + count);
            using var bytes = await part.ArrayBuffer();
            return bytes.ReadBytes();
        });
        var outcome = new Outcome([], [], files.Count, folder is not null && LocalModels.IsInFolderAbove(folder, files));
        foreach (var model in found)
        {
            report($"Adding {model.Name}");
            try
            {
                if (await AddAsync(folder, model, all) is { } why) outcome.Left.Add((model.Name, why));
                else outcome.Added.Add(model.Name);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Console.WriteLine($"[models] a model of the chosen folder can't be added: {ex}");
                outcome.Left.Add((model.Name, ex is InvalidDataException or EndOfStreamException ? ModelKinds.Damaged : ex.Message));
            }
        }
        foreach (var parts in all.Keys.Select(path => Part().Match(path)).Where(m => m.Success).GroupBy(m => (Name: m.Groups["name"].Value, Of: int.Parse(m.Groups["of"].Value))).Where(g => g.Count() < g.Key.Of))
            outcome.Left.Add((parts.Key.Name[(parts.Key.Name.LastIndexOf('/') + 1)..], $"Some of its {parts.Key.Of} files are missing."));
        await brain.OnDeviceAsync();
        return outcome;
    }

    /// <summary>One file of a model in several files, as llama.cpp names them.</summary>
    [GeneratedRegex(@"^(?<name>.+)-\d{5}-of-(?<of>\d{5})\.gguf$", RegexOptions.IgnoreCase)]
    private static partial Regex Part();

    /// <summary>Null: it can be used. Otherwise why not, and nothing of it stays.</summary>
    async Task<string?> AddAsync(string? folder, LocalModel model, Dictionary<string, FileSystemFileHandle> all)
    {
        var mark = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{folder}/{model.Path} {model.SizeBytes}")))[..16].ToLowerInvariant();
        var chosen = LocalModels.Choose(model, UserFiles.Prefix + mark + "/files"); // the worker wants a name in two parts
        // A folder "someone/something" looks like a repository of Hugging Face and may be the user's own. Only a name that is public for certain, of our list or of a download, may be asked about there.
        bool Ours(HubModelOption m) => ModelCatalogue.All.Any(o => o.Repo == m.Repo && o.File == m.File);
        if (!Ours(chosen.Model) && !await source.Store.ExistsAsync(source.CacheKey(chosen.Files[0].Repo, chosen.Files[0].File))) chosen = LocalModels.Choose(model, UserFiles.Prefix + mark + "/files", true);
        var linked = new List<string>();
        foreach (var (repo, file, path) in chosen.Files)
        {
            var key = source.CacheKey(repo, file);
            if (await source.Cache.CheckLinkAsync(key) is not null) await source.Cache.UnlinkAsync(key); // changed since, or the browser would ask again: the choice was the answer
            if (await source.Store.ExistsAsync(key)) continue; // downloaded, or chosen before
            await source.Cache.LinkAsync(key, all[path]);
            linked.Add(key);
        }
        string? why;
        try
        {
            var (main, start) = (chosen.Model, default(GGUFModel));
            // Each file has its own buffer: the parser has to see that it is a model in several files.
            await using (var whole = await GGUFSplitStream.OpenAsync(main.File!, async name => new BufferedStream(await source.OpenAsync(main.Repo!, name), 1 << 20))) start = await GGUFParser.ParseHeaderAsync(whole);
            why = ModelKinds.WhyNot(start, model.SizeBytes);
            if (why is null)
            {
                if (!Ours(main)) // one of ours is on the list already
                    await engine.AddAsync(new ModelInfo(main.Name, main.Name.StartsWith("hf.co/", StringComparison.OrdinalIgnoreCase) ? main.Name[6..] : main.Name, (folder is null ? "A file of yours." : $"In your folder \"{folder}\".") + " BrainSpawn reads it where it is and leaves it as it is.",
                        model.SizeBytes, main.Repo!, main.File!, 0) { Eyes = GGUFGraphBuilder.TakesPictures(start) ? main.VisionFile : null, EyesBytes = GGUFGraphBuilder.TakesPictures(start) ? main.VisionBytes : 0 }.With(start));
                return null;
            }
        }
        catch { foreach (var key in linked) await source.Cache.UnlinkAsync(key); throw; }
        foreach (var key in linked) await source.Cache.UnlinkAsync(key);
        return why;
    }
}
