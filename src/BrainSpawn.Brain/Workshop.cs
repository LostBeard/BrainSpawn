using System.Runtime.Versioning;

namespace BrainSpawn.Brain;

/// <summary>Makes things with the models of a native engine, one after the other, and keeps them in a folder: a file each with a name that people can read, and beside them, in "about", how they were made.</summary>
[UnsupportedOSPlatform("browser")]
public sealed class Workshop : IAsyncDisposable
{
    readonly NativeBrain _brain;
    readonly JsonFiles<Creation> _made;
    readonly JobQueue<Creation> _queue;

    public Workshop(NativeBrain brain, string folder, Action<string> log)
    {
        (_brain, Folder) = (brain, Path.GetFullPath(folder));
        _made = new(Path.Combine(Folder, "about"), BrainJson.Default.Creation, c => c.Id, Creation.Checked, log);
        _queue = new(c => c.Id, c => c.Prompt.Length, MakeAsync, log, patience: 120); // a part takes a while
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
    public void Start(Creation wish) => _queue.Start((Creation.Checked(wish) ?? throw new ArgumentException("That is nothing that can be made here.")) with { FileName = null, Bytes = 0, Seconds = 0 });

    /// <summary>Ends it, or forgets why it has failed.</summary>
    public Task StopAsync(string id) => _queue.StopAsync(id);

    /// <summary>The path of its file. Null when it is not there.</summary>
    public async Task<string?> FileOfAsync(string id) => (await _made.ListAsync()).Find(c => c.Id == id) is { FileName: not null } made && File.Exists(PathOf(made)) ? PathOf(made) : null;

    public async Task DeleteAsync(string id)
    {
        if (await FileOfAsync(id) is { } file) File.Delete(file); // first of all: if another program has it open, both stay
        if (Assistant.IsId(id)) await _made.DeleteAsync(id);
    }

    async Task MakeAsync(Creation wish, Action<long, long> report, CancellationToken stop)
    {
        Directory.CreateDirectory(Folder);
        wish = wish with { FileName = wish.NameOfFile() };
        var (unfinished, bytes, said) = (PathOf(wish) + ".part", 0L, 0);
        try
        {
            await using (var file = File.Create(unfinished))
            {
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
            }
            File.Move(unfinished, PathOf(wish), overwrite: true);
        }
        catch
        {
            File.Delete(unfinished);
            throw;
        }
        await _made.SaveAsync(wish with { At = DateTimeOffset.Now, Bytes = Wave.HeaderLength + bytes, Seconds = bytes / 2.0 / NaturalVoice.Rate });
    }

    public async ValueTask DisposeAsync() => await _queue.StopAllAsync();
}
