using System.Runtime.Versioning;
using SpawnDev.AI.Server;

namespace BrainSpawn.Brain;

/// <summary>Has things made one after the other, by a native engine or by another device of the hive, and keeps them in a folder: a file each with a name that people can read, and beside them, in "about", how they were made.</summary>
[UnsupportedOSPlatform("browser")]
public sealed class Workshop : IPictures, IAsyncDisposable
{
    readonly NativeBrain _brain;
    readonly IMaker _here;
    readonly JsonFiles<Creation> _made;
    readonly JobQueue<Creation> _queue;

    public Workshop(NativeBrain brain, string folder, Action<string> log)
    {
        (_brain, _here, Folder) = (brain, new NativeMaker(brain), Path.GetFullPath(folder));
        _made = new(Path.Combine(Folder, "about"), BrainJson.Default.Creation, c => c.Id, Creation.Checked, log);
        _queue = new(c => c.Id, c => c.Work, MakeAsync, log, patience: 120); // a part takes a while
    }

    /// <summary>Where the files are.</summary>
    public string Folder { get; }

    /// <summary>What makes things on another device of the hive, which has this id (<see cref="Creation.On"/>). Null: there is no hive.</summary>
    public Func<string, IMaker>? Elsewhere { get; set; }

    /// <summary>What is being made, and what was. A file that the user has taken out of the folder is not there any more.</summary>
    public async Task<WorkshopState> LookAsync()
    {
        var making = _queue.All.ConvertAll(j => new Making(j.What, j.State)); // first of all, or what is done meanwhile would be in neither
        return new(making, [.. (await _made.ListAsync()).Where(c => c.FileName is not null && File.Exists(PathOf(c)) && !making.Exists(m => m.What.Id == c.Id)).OrderByDescending(c => c.At)]);
    }

    string PathOf(Creation made) => Path.Combine(Folder, made.FileName!);

    /// <summary>Starts it, or puts it behind the others. Throws an <see cref="ArgumentException"/> when that is nothing it can make.</summary>
    public void Start(Creation wish) => _queue.Start(Creation.Wish(wish));

    public Task<ModelInfo?> PainterAsync() => _brain.PainterAsync();

    Task<Creation> IPictures.DrawAsync(Creation wish, CancellationToken stop)
    {
        Start(wish);
        return IPictures.WaitAsync(wish.Id, LookAsync, StopAsync, stop);
    }

    /// <summary>Ends it, or forgets why it has failed.</summary>
    public Task StopAsync(string id) => _queue.StopAsync(id);

    /// <summary>The path of its file, and what is in it. Null when it is not there.</summary>
    public async Task<(string Path, string MediaType)?> FileOfAsync(string id) => (await _made.ListAsync()).Find(c => c.Id == id) is { FileName: not null } made && File.Exists(PathOf(made)) ? (PathOf(made), made.MediaType) : null;

    /// <summary>Puts a picture of the user's into the library, so that others can be made from it.</summary>
    /// <param name="png">The file.</param>
    /// <param name="name">What it was called.</param>
    /// <exception cref="ArgumentException">It is no picture that can be read. The message says why.</exception>
    public Task<Creation> KeepAsync(byte[] png, string? name)
    {
        var picture = AiImageInput.FromPng(png);
        return KeepAsync(Creation.Bring(name, picture.Width, picture.Height), png);
    }

    /// <summary>Puts the voice of a person into the library, so that speech can be made with it.</summary>
    /// <param name="wave">The file: <see cref="RecordedVoice.ToRead"/>, read aloud.</param>
    /// <param name="name">Whose voice it is.</param>
    /// <exception cref="ArgumentException">It is no such recording, or other words were heard. The message says so.</exception>
    public async Task<Creation> KeepVoiceAsync(byte[] wave, string? name, CancellationToken stop)
    {
        var (sound, rate) = Wave.Read(wave);
        var voice = Creation.Record(name, sound.Length / (double)rate);
        return RecordedVoice.WrongWords(await _brain.HearAsync(sound, rate, "en", stop)) is { } wrong ? throw new ArgumentException(wrong) : await KeepAsync(voice, wave);
    }

    async Task<Creation> KeepAsync(Creation brought, byte[] file)
    {
        brought = brought with { Bytes = file.Length, FileName = brought.NameOfFile() };
        Directory.CreateDirectory(Folder);
        await File.WriteAllBytesAsync(PathOf(brought), file);
        await _made.SaveAsync(brought);
        return brought;
    }

    /// <summary>Puts something from a backup into the library, as it was. What is here already stays.</summary>
    /// <param name="file">Its file, whole.</param>
    /// <exception cref="ArgumentException">It is nothing that can be in the library.</exception>
    /// <exception cref="IOException">The file did not arrive whole, or there is no room for it. Nothing of it is kept then.</exception>
    public async Task RestoreAsync(Creation? made, Stream file, CancellationToken stop)
    {
        if (Creation.ForBackup(made) is not { } good) throw new ArgumentException("This can't be restored here.");
        if ((await _made.ListAsync()).Exists(c => c.Id == good.Id)) return;
        Directory.CreateDirectory(Folder);
        good = good with { FileName = good.NameOfFile() };
        if (File.Exists(PathOf(good))) good = good with { FileName = good.PackedName }; // somebody else's file has the name already
        var unfinished = PathOf(good) + ".part";
        try
        {
            await using (var to = File.Create(unfinished))
            {
                var piece = new byte[1 << 20];
                for (int read; (read = await file.ReadAsync(piece, stop)) > 0; await to.WriteAsync(piece.AsMemory(0, read), stop))
                    if (to.Length + read > good.Bytes) throw new IOException("The file is larger than it should be.");
                if (to.Length != good.Bytes) throw new IOException("The file didn't arrive whole.");
            }
            await WholeFile.MoveAsync(unfinished, PathOf(good));
        }
        catch
        {
            File.Delete(unfinished);
            throw;
        }
        await _made.SaveAsync(good);
    }

    public async Task DeleteAsync(string id)
    {
        if (await FileOfAsync(id) is { } file) File.Delete(file.Path); // first of all: if another program has it open, both stay
        if (Assistant.IsId(id)) await _made.DeleteAsync(id);
    }

    async Task MakeAsync(Creation wish, JobReport report, CancellationToken stop)
    {
        Directory.CreateDirectory(Folder);
        wish = wish with { FileName = wish.NameOfFile() };
        var unfinished = PathOf(wish) + ".part";
        try
        {
            var maker = wish.On is null ? _here : Elsewhere?.Invoke(wish.On) ?? throw new IOException("This device is no longer in a hive.");
            var sources = new List<Bytes>();
            foreach (var id in wish.Sources())
                sources.Add(new((await _made.ListAsync()).Find(c => c.Id == id) is { FileName: not null } one && wish.Suits(one) && File.Exists(PathOf(one)) ? await File.ReadAllBytesAsync(PathOf(one), stop) : throw new IOException(wish.SourceIsGone)));
            var clock = System.Diagnostics.Stopwatch.StartNew();
            await using (var file = File.Create(unfinished))
            {
                var made = await maker.MakeAsync(wish, sources, async piece => { using (piece) await file.WriteAsync(((Bytes)piece).Data, stop); }, report, stop);
                if (made.Start is not null)
                {
                    file.Position = 0;
                    await file.WriteAsync(made.Start, stop);
                }
                wish = wish with { Bytes = file.Length, Seed = made.What.Seed, Seconds = made.What.Seconds, Took = Math.Round(clock.Elapsed.TotalSeconds, 1) };
            }
            await WholeFile.MoveAsync(unfinished, PathOf(wish));
        }
        catch
        {
            File.Delete(unfinished);
            throw;
        }
        await _made.SaveAsync(wish with { At = DateTimeOffset.Now });
    }

    public async ValueTask DisposeAsync() => await _queue.StopAllAsync();
}
