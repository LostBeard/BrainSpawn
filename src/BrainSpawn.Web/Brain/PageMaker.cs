using BrainSpawn.Brain;
using SpawnDev.AI.Server;
using SpawnDev.SpawnJS.JSObjects;

namespace BrainSpawn.Web.Brain;

/// <summary>A piece of a file that the browser holds, perhaps on its disk.</summary>
public sealed class BlobPiece(Blob data) : IPiece
{
    public Blob Data => data;
    public long Length { get; } = data.Size;
    public void Dispose() => data.Dispose();
}

/// <summary>A piece in JavaScript's memory.</summary>
public sealed class ArrayPiece(TypedArray data) : IPiece
{
    public TypedArray Data => data;
    public long Length { get; } = data.ByteLength;
    public void Dispose() => data.Dispose();
}

/// <summary>Makes things with the models in this browser. Neither pictures nor sound pass through .NET here.</summary>
public sealed class PageMaker(WorkerEngine engine) : IMaker
{
    public async Task<Made> MakeAsync(Creation wish, IReadOnlyList<IPiece> sources, Func<IPiece, Task> write, JobReport report, CancellationToken stop)
    {
        var here = await engine.OnDeviceAsync();
        if (here.GetValueOrDefault(wish.Model) is not { Complete: true }) throw new IOException($"{ModelCatalogue.Known(wish.Model)?.Title} is no longer on this device. Download it and try again."); // it would do so without asking
        if (wish.Kind != Creation.Speech)
            using (await engine.Turns.EnterAsync(true, stop, wish.Waits(report))) return await ShowAsync(wish, sources, write, report, stop);
        if (!wish.IsInOwnVoice) return await SayAsync(wish, (part, by) => engine.SpeakAsync(part, NaturalVoice.Find(by)!), write, report, stop);
        var (voice, listens) = ("own:" + Guid.NewGuid().ToString("N"), here.GetValueOrDefault(ModelCatalogue.ForListening.Name) is { Complete: true });
        try
        {
            using (var sound = await SoundFile.ReadAsync(sources[0], NaturalVoice.Rate)) await engine.PrepareVoiceAsync(voice, sound, wish.Words!, stop);
            return await SayAsync(wish, (part, _) => engine.SpeakLikeAsync(part, voice, listens, stop), write, report, stop);
        }
        finally { await engine.ForgetVoiceAsync(voice); }
    }

    /// <summary>A picture, a video or an object.</summary>
    async Task<Made> ShowAsync(Creation wish, IReadOnlyList<IPiece> sources, Func<IPiece, Task> write, JobReport report, CancellationToken stop)
    {
        var files = new List<Blob>();
        var ours = new List<Blob>();
        try
        {
            foreach (var source in sources)
            {
                if (source is BlobPiece blob) { files.Add(blob.Data); continue; }
                ours.Add(new([((ArrayPiece)source).Data], new BlobOptions { Type = "image/png" }));
                files.Add(ours[^1]);
            }
            var (pixels, sizes) = files.Count > 0 ? await PictureFile.PixelsAsync(files) : (null, []);
            List<AiImageInput> given = [.. sizes.Select(s => new AiImageInput(s.Width, s.Height, []))];
            var (piece, seed) = wish.Kind switch { Creation.Video => await FilmAsync(), Creation.Object => await ShapeAsync(), _ => await DrawAsync() };
            using (piece)
            {
                stop.ThrowIfCancellationRequested();
                await write(piece);
            }
            return new(wish with { Seed = seed });

            async Task<(IPiece, int)> DrawAsync()
            {
                var (picture, seed) = await engine.DrawAsync(wish.ToDraw(report, given), pixels, stop);
                return (new BlobPiece(picture), seed);
            }

            async Task<(IPiece, int)> ShapeAsync()
            {
                var (file, seed) = await engine.ShapeAsync(wish.ToShape(report, given[0]), pixels!, stop);
                using (file) return (new ArrayPiece(new Uint8Array(file)), seed);
            }

            async Task<(IPiece, int)> FilmAsync()
            {
                var (file, seed) = await engine.FilmAsync(wish.ToFilm(report, given), pixels, stop);
                using (file) return (new ArrayPiece(new Uint8Array(file)), seed);
            }
        }
        finally { foreach (var one in ours) one.Dispose(); }
    }

    static async Task<Made> SayAsync(Creation wish, Func<string, string, Task<Float32Array>> say, Func<IPiece, Task> write, JobReport report, CancellationToken stop)
    {
        var (bytes, said) = (0L, 0);
        await write(new Bytes(Wave.Header(0)));
        var lines = wish.Lines().Select(l => (Parts: NaturalVoice.Parts(l.Text), l.Voice)).ToList();
        var total = lines.Sum(l => l.Parts.Sum(p => p.Length));
        foreach (var (parts, voice) in lines)
        {
            if (bytes > 0)
            {
                var silence = new byte[(int)(Script.Pause * NaturalVoice.Rate) * 4];
                await write(new Bytes(silence));
                bytes += silence.Length;
            }
            foreach (var part in parts)
            {
                stop.ThrowIfCancellationRequested();
                using var sound = new ArrayPiece(await say(part, voice));
                stop.ThrowIfCancellationRequested();
                await write(sound);
                bytes += sound.Length;
                report(said += part.Length, total);
            }
        }
        await write(new Bytes(Wave.MadeByAi));
        return new(wish with { Seconds = bytes / 4.0 / NaturalVoice.Rate }, Wave.Header(bytes, floats: true, after: Wave.MadeByAi.Length));
    }
}
