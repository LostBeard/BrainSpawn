using BrainSpawn.Brain;
using BrainSpawn.Web.Chat;
using SpawnDev.AI.Server;
using SpawnDev.SpawnJS;
using SpawnDev.SpawnJS.JSObjects;

namespace BrainSpawn.Web.Brain;

/// <summary>Has things made in this page or by another device of the hive, and keeps them in the browser's private storage of this site. The files themselves stay outside .NET all the way.</summary>
public sealed class BrowserWorkshop : IWorkshop
{
    const string Files = "made-files";
    readonly IMaker _here;
    readonly JsonFolder<Creation> _about = new("made", BrainJson.Default.Creation);
    readonly JobQueue<Creation> _queue;
    readonly Dictionary<string, string> _addresses = [];
    List<Creation>? _made;
    bool _tidy;

    public BrowserWorkshop(WorkerEngine engine)
    {
        _here = new PageMaker(engine);
        _queue = new(c => c.Id, c => c.Work, MakeAsync, line => Console.WriteLine("[made] " + line), patience: 120); // a part takes a while
    }

    public bool NeedsPage => true;

    /// <summary>What makes things on another device of the hive, which has this id (<see cref="Creation.On"/>).</summary>
    public Func<string, IMaker>? Elsewhere { get; set; }

    static async Task<FileSystemDirectoryHandle> FolderAsync()
    {
        using var navigator = new Navigator();
        using var storage = navigator.Storage;
        using var root = await storage.GetDirectory();
        return await root.GetDirectoryHandle(Files, true);
    }

    public async Task<WorkshopState> LookAsync()
    {
        var making = _queue.All.ConvertAll(j => new Making(j.What, j.State)); // first of all, or what is done meanwhile would be in neither
        if (_made is null || !_queue.Busy) // while something is made this is asked twice a second
        {
            var made = (await _about.ListAsync()).Select(Creation.Checked).OfType<Creation>().Where(c => c.FileName is not null).OrderByDescending(c => c.At).ToList();
            if (!_tidy) { _tidy = true; await TidyAsync(made); }
            _made = made;
        }
        return new(making, [.. _made.Where(c => !making.Exists(m => m.What.Id == c.Id))]);
    }

    /// <summary>A page that was closed while it made something leaves a file that belongs to nothing. Another page may be at work now, so only old ones go.</summary>
    static async Task TidyAsync(List<Creation> made)
    {
        using var folder = await FolderAsync();
        foreach (var (name, handle) in await folder.EntriesList())
        {
            using (handle)
            {
                if (made.Exists(c => c.FileName == name)) continue;
                using var entry = await folder.GetFileHandle(name);
                using var file = await entry.GetFile();
                if (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - file.LastModified > 86_400_000) await folder.RemoveEntry(name);
            }
        }
    }

    public Task StartAsync(Creation wish)
    {
        _ = Room.KeepAsync();
        _queue.Start((Creation.Checked(wish) is { Kind: not Creation.Given } good ? good : throw new ArgumentException("That is nothing that can be made here.")) with { FileName = null, Bytes = 0, Seconds = 0 });
        return Task.CompletedTask;
    }

    public Task StopAsync(string id) => _queue.StopAsync(id);

    public async Task<Creation> KeepAsync(Blob picture, string name, int width, int height)
    {
        _ = Room.KeepAsync();
        var given = Creation.Bring(name, width, height) with { Bytes = picture.Size };
        var file = given.NameOfFile();
        given = given with { FileName = file };
        using var folder = await FolderAsync();
        using var entry = await folder.GetFileHandle(file, true);
        using (var stream = await entry.CreateWritable())
        {
            await stream.Write(picture);
            await stream.Close();
        }
        await _about.SaveAsync(given.Id, given);
        _made = null;
        return given;
    }

    public async Task DeleteAsync(string id)
    {
        if (_addresses.Remove(id, out var address)) URL.RevokeObjectURL(address);
        var made = (await _about.ReadAsync(id))?.FileName;
        await _about.DeleteAsync(id);
        _made = null;
        if (made is null) return;
        using var folder = await FolderAsync();
        await folder.RemoveEntry(made);
    }

    public async Task<string> AddressAsync(Creation made)
    {
        if (_addresses.TryGetValue(made.Id, out var known)) return known;
        using var folder = await FolderAsync();
        using var entry = await folder.GetFileHandle(made.FileName!);
        using var file = await entry.GetFile();
        using var typed = file.Slice(0, made.Bytes, made.MediaType); // still on the disk
        return _addresses[made.Id] = URL.CreateObjectURL(typed);
    }

    async Task MakeAsync(Creation wish, JobReport report, CancellationToken stop)
    {
        var maker = wish.On is null ? _here : Elsewhere?.Invoke(wish.On) ?? throw new IOException("This device is in no hive any more.");
        var name = wish.NameOfFile();
        wish = wish with { FileName = name };
        using var folder = await FolderAsync();
        using var entry = await folder.GetFileHandle(name, true);
        using var file = await entry.CreateWritable();
        var sources = new List<BlobPiece>();
        try
        {
            foreach (var id in wish.Sources()) sources.Add(new(await FileOfAsync(id)));
            var bytes = 0L;
            var made = await maker.MakeAsync(wish, sources, async piece =>
            {
                using (piece)
                {
                    await (piece switch { BlobPiece blob => file.Write(blob.Data), ArrayPiece array => file.Write(array.Data), _ => file.Write(((Bytes)piece).Data) });
                    bytes += piece.Length;
                }
            }, report, stop);
            stop.ThrowIfCancellationRequested();
            if (made.Start is not null)
            {
                await file.Seek(0);
                await file.Write(made.Start);
            }
            await file.Close(); // only now is it there
            wish = wish with { Bytes = bytes, Seed = made.What.Seed, Seconds = made.What.Seconds };
        }
        catch
        {
            try { await file.Abort("it is not needed any more"); await folder.RemoveEntry(name); }
            catch (JSException ex) { Console.WriteLine($"[made] what was begun could not be removed: {ex.Message}"); }
            throw;
        }
        finally { foreach (var source in sources) source.Dispose(); }
        await _about.SaveAsync(wish.Id, wish with { At = DateTimeOffset.Now });
        _made = null;
    }

    async Task<Blob> FileOfAsync(string id)
    {
        if (Creation.Checked(await _about.ReadAsync(id))?.FileName is not { } name) throw new IOException("A picture it was to be made from is not in the library any more.");
        using var folder = await FolderAsync();
        using var entry = await folder.GetFileHandle(name);
        return await entry.GetFile();
    }
}
