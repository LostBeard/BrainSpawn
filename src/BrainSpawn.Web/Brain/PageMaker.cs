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
        if ((await engine.OnDeviceAsync()).GetValueOrDefault(wish.Model) is not { Complete: true }) throw new IOException($"{ModelCatalogue.Known(wish.Model)?.Title} is not on this device any more. Download it, and try again."); // it would do so without asking
        return await (wish.Kind == Creation.Speech ? SayAsync(wish, write, report, stop) : ShowAsync(wish, sources, write, report, stop));
    }

    /// <summary>A picture or a video.</summary>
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
            var (piece, seed) = wish.Kind == Creation.Video ? await FilmAsync() : await DrawAsync();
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

            async Task<(IPiece, int)> FilmAsync()
            {
                var (file, seed) = await engine.FilmAsync(wish.ToFilm(report, given), pixels, stop);
                using (file) return (new ArrayPiece(new Uint8Array(file)), seed);
            }
        }
        finally { foreach (var one in ours) one.Dispose(); }
    }

    async Task<Made> SayAsync(Creation wish, Func<IPiece, Task> write, JobReport report, CancellationToken stop)
    {
        var (bytes, said) = (0L, 0);
        await write(new Bytes(Wave.Header(0)));
        var parts = NaturalVoice.Parts(wish.Prompt);
        foreach (var part in parts)
        {
            stop.ThrowIfCancellationRequested();
            using var sound = new ArrayPiece(await engine.SpeakAsync(part, NaturalVoice.Find(wish.Voice)!));
            stop.ThrowIfCancellationRequested();
            await write(sound);
            bytes += sound.Length;
            report(said += part.Length, parts.Sum(p => p.Length));
        }
        return new(wish with { Seconds = bytes / 4.0 / NaturalVoice.Rate }, Wave.Header(bytes, floats: true));
    }
}
