using System.Runtime.Versioning;
using SpawnDev.AI.Server;

namespace BrainSpawn.Brain;

/// <summary>Makes things with the models of a native engine, one after the other, and keeps them in a folder: a file each with a name that people can read, and beside them, in "about", how they were made.</summary>
[UnsupportedOSPlatform("browser")]
public sealed class Workshop : IPictures, IAsyncDisposable
{
    readonly NativeBrain _brain;
    readonly JsonFiles<Creation> _made;
    readonly JobQueue<Creation> _queue;

    public Workshop(NativeBrain brain, string folder, Action<string> log)
    {
        (_brain, Folder) = (brain, Path.GetFullPath(folder));
        _made = new(Path.Combine(Folder, "about"), BrainJson.Default.Creation, c => c.Id, Creation.Checked, log);
        _queue = new(c => c.Id, c => c.Work, MakeAsync, log, patience: 120); // a part takes a while
    }

    /// <summary>Where the files are.</summary>
    public string Folder { get; }

    /// <summary>What is being made, and what was. A file that the user has taken out of the folder is not there any more.</summary>
    public async Task<WorkshopState> LookAsync()
    {
        var making = _queue.All.ConvertAll(j => new Making(j.What, j.State)); // first of all, or what is done meanwhile would be in neither
        return new(making, [.. (await _made.ListAsync()).Where(c => c.FileName is not null && File.Exists(PathOf(c)) && !making.Exists(m => m.What.Id == c.Id)).OrderByDescending(c => c.At)]);
    }

    string PathOf(Creation made) => Path.Combine(Folder, made.FileName!);

    /// <summary>Starts it, or puts it behind the others. Throws an <see cref="ArgumentException"/> when that is nothing it can make.</summary>
    public void Start(Creation wish) => _queue.Start((Creation.Checked(wish) is { Kind: not Creation.Given } good ? good : throw new ArgumentException("That is nothing that can be made here.")) with { FileName = null, Bytes = 0, Seconds = 0 });

    public async Task<string?> PainterAsync() => (await _brain.PainterAsync())?.Name;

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
    public async Task<Creation> KeepAsync(byte[] png, string? name)
    {
        var picture = AiImageInput.FromPng(png);
        var given = Creation.Bring(name, picture.Width, picture.Height) with { Bytes = png.Length };
        given = given with { FileName = given.NameOfFile() };
        Directory.CreateDirectory(Folder);
        await File.WriteAllBytesAsync(PathOf(given), png);
        await _made.SaveAsync(given);
        return given;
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
            wish = await (wish.Kind == Creation.Picture ? DrawAsync(wish, unfinished, report, stop) : SayAsync(wish, unfinished, report, stop));
            File.Move(unfinished, PathOf(wish), overwrite: true);
        }
        catch
        {
            File.Delete(unfinished);
            throw;
        }
        await _made.SaveAsync(wish with { At = DateTimeOffset.Now });
    }

    async Task<Creation> DrawAsync(Creation wish, string path, JobReport report, CancellationToken stop)
    {
        var sources = new List<AiImageInput>();
        foreach (var id in wish.Sources())
            sources.Add(AiImageInput.FromPng(await FileOfAsync(id) is { } one ? await File.ReadAllBytesAsync(one.Path, stop) : throw new IOException("A picture it was to be made from is not in the library any more.")));
        var made = await _brain.DrawAsync(wish.ToDraw(report, sources), stop);
        var file = await Task.Run(() => PngEncoder.EncodeRgba(made.Rgba, made.Width, made.Height), stop);
        await File.WriteAllBytesAsync(path, file, stop);
        return wish with { Bytes = file.Length, Seed = made.Seed };
    }

    async Task<Creation> SayAsync(Creation wish, string path, JobReport report, CancellationToken stop)
    {
        var (bytes, said) = (0L, 0);
        await using var file = File.Create(path);
        await file.WriteAsync(Wave.Header(0), stop);
        var parts = NaturalVoice.Parts(wish.Prompt, NaturalVoice.ShortPart);
        foreach (var part in parts)
        {
            await _brain.SpeakAsync(part, NaturalVoice.Find(wish.Voice)!, async sound =>
            {
                var samples = Wave.Short(sound);
                await file.WriteAsync(samples, stop);
                bytes += samples.Length;
            }, stop);
            report(said += part.Length, parts.Sum(p => p.Length));
        }
        file.Position = 0;
        await file.WriteAsync(Wave.Header(bytes), stop);
        return wish with { Bytes = Wave.HeaderLength + bytes, Seconds = bytes / 2.0 / NaturalVoice.Rate };
    }

    public async ValueTask DisposeAsync() => await _queue.StopAllAsync();
}
