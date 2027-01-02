using System.Runtime.Versioning;
using SpawnDev.AI.Server;

namespace BrainSpawn.Brain;

/// <summary>A piece of a file. In a browser it lies outside .NET, so whoever passes it on does not ask what is in it. Who gets it, disposes it.</summary>
public interface IPiece : IDisposable
{
    long Length { get; }
}

/// <summary>A piece in .NET's memory, as the desktop app has them.</summary>
public sealed record Bytes(byte[] Data) : IPiece
{
    public long Length => Data.Length;
    public void Dispose() { }
}

/// <summary>What a wish has become.</summary>
/// <param name="What">The wish, with what is only known now: the seed, and how long it plays.</param>
/// <param name="Start">Belongs at the beginning of the file, in the place of as many bytes that were written there before this was known.</param>
public sealed record Made(Creation What, byte[]? Start = null);

/// <summary>Makes things with models, and does not keep them: this device, or another one of the hive.</summary>
public interface IMaker
{
    /// <param name="sources">The files of <see cref="Creation.Sources"/>, each in one piece.</param>
    /// <param name="write">Gets the file, piece by piece, while it is being made.</param>
    /// <exception cref="IOException">With a sentence for the user.</exception>
    Task<Made> MakeAsync(Creation wish, IReadOnlyList<IPiece> sources, Func<IPiece, Task> write, JobReport report, CancellationToken stop);
}

/// <summary>Makes them with the models of a native engine.</summary>
[UnsupportedOSPlatform("browser")]
public sealed class NativeMaker(NativeBrain brain) : IMaker
{
    public Task<Made> MakeAsync(Creation wish, IReadOnlyList<IPiece> sources, Func<IPiece, Task> write, JobReport report, CancellationToken stop) =>
        wish.Kind switch
        {
            Creation.Picture => DrawAsync(wish, sources, write, report, stop),
            Creation.Video => FilmAsync(wish, sources, write, report, stop),
            Creation.Object => ShapeAsync(wish, sources, write, report, stop),
            _ => SayAsync(wish, sources, write, report, stop),
        };

    static List<AiImageInput> Pictures(IReadOnlyList<IPiece> sources) => [.. sources.Select(s => AiImageInput.FromPng(((Bytes)s).Data))];

    async Task<Made> DrawAsync(Creation wish, IReadOnlyList<IPiece> sources, Func<IPiece, Task> write, JobReport report, CancellationToken stop)
    {
        var made = await brain.DrawAsync(wish.ToDraw(report, Pictures(sources)), stop, wish.Waits(report));
        await write(new Bytes(await Task.Run(() => PngEncoder.EncodeRgba(made.Rgba, made.Width, made.Height), stop)));
        return new(wish with { Seed = made.Seed });
    }

    async Task<Made> FilmAsync(Creation wish, IReadOnlyList<IPiece> sources, Func<IPiece, Task> write, JobReport report, CancellationToken stop)
    {
        var made = await brain.FilmAsync(wish.ToFilm(report, Pictures(sources)), stop, wish.Waits(report));
        await write(new Bytes(made.File.Bytes));
        return new(wish with { Seed = made.Seed });
    }

    async Task<Made> ShapeAsync(Creation wish, IReadOnlyList<IPiece> sources, Func<IPiece, Task> write, JobReport report, CancellationToken stop)
    {
        var made = await brain.ShapeAsync(wish.ToShape(report, Pictures(sources)[0]), stop, wish.Waits(report));
        await write(new Bytes(made.Glb));
        return new(wish with { Seed = made.Seed });
    }

    async Task<Made> SayAsync(Creation wish, IReadOnlyList<IPiece> sources, Func<IPiece, Task> write, JobReport report, CancellationToken stop)
    {
        var (bytes, said) = (0L, 0);
        await write(new Bytes(Wave.Header(0)));
        var lines = wish.Lines();
        var people = new Dictionary<string, NativeBrain.KeptVoice>();
        foreach (var (id, file) in wish.IsInOwnVoice ? wish.Sources().Zip(sources) : [])
        {
            var (sound, rate) = Wave.Read(((Bytes)file).Data);
            people[wish.Cast is null ? wish.Voice! : id] = new(new(sound, rate, wish.Words!));
        }
        var parts = lines.SelectMany(l => NaturalVoice.Parts(l.Text, people.ContainsKey(l.Voice) ? NaturalVoice.LongestPart : NaturalVoice.ShortPart)).ToList();
        var (left, total) = (new Queue<string>(parts), parts.Sum(p => p.Length));
        try
        {
            foreach (var line in lines)
            {
                if (bytes > 0) await WriteAsync(new byte[(int)(Script.Pause * NaturalVoice.Rate) * 2]);
                if (people.TryGetValue(line.Voice, out var person)) await brain.SpeakAsync(line.Text, person, KeepAsync, stop);
                else await brain.SpeakAsync(line.Text, NaturalVoice.Find(line.Voice)!, KeepAsync, stop);
            }
        }
        finally { foreach (var person in people.Values) person.Dispose(); }
        await write(new Bytes(Wave.MadeByAi));
        return new(wish with { Seconds = bytes / 2.0 / NaturalVoice.Rate }, Wave.Header(bytes, after: Wave.MadeByAi.Length));

        async Task KeepAsync(float[] sound)
        {
            await WriteAsync(Wave.Short(sound));
            report(said += left.Dequeue().Length, total);
        }

        async Task WriteAsync(byte[] samples)
        {
            await write(new Bytes(samples));
            bytes += samples.Length;
        }
    }
}
