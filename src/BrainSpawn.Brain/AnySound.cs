using ILGPU.Runtime;
using SpawnDev.Codecs.Audio.Flac;
using SpawnDev.Codecs.Audio.Mp3;
using SpawnDev.Codecs.Audio.Opus;
using SpawnDev.Codecs.Container.Ogg;

namespace BrainSpawn.Brain;

/// <summary>Sound files as other programs have them: WAV, FLAC, MP3, and Ogg Opus, which phones use for voice messages. Their first bytes say what they are, not their name.</summary>
public static class AnySound
{
    /// <summary>In bytes, for all but WAV. More than an hour of speech in one channel.</summary>
    const int MostPacked = 64 << 20;

    /// <summary>One channel, each sample from -1 to 1, and how many there are for a second.</summary>
    /// <exception cref="ArgumentException">With a sentence: it is another kind of file, a damaged one, or too long.</exception>
    public static async Task<(float[] Sound, int Rate)> ReadAsync(byte[] file, Accelerator accelerator, CancellationToken stop = default)
    {
        try
        {
            if (Begins("RIFF"u8)) return Wave.Read(file, mixed: true);
            if (Begins("fLaC"u8))
            {
                if (file.Length > MostPacked) throw TooLong();
                using var flac = new FlacDecoderGpu(accelerator);
                var read = await flac.DecodeFloatAsync(file);
                return (Mixed(read.PlanarFloat!, read.Channels), read.SampleRateHz);
            }
            if (Begins("ID3"u8) || (file.Length > 4 && file[0] == 0xFF && (file[1] & 0xE6) == 0xE2)) // what comes after the first eleven bits says layer 3; in AAC it is another one
            {
                if (file.Length > MostPacked) throw TooLong();
                using var mp3 = new Mp3DecoderGpu(accelerator);
                var read = await mp3.DecodeFloatAsync(file);
                return (Mixed(read.PlanarFloat!, read.Channels), read.SampleRateHz);
            }
            if (Begins("OggS"u8)) return file.Length > MostPacked ? throw TooLong() : await OpusAsync(file, accelerator, stop);
        }
        catch (Exception ex) when (ex is not (ArgumentException or OperationCanceledException or AcceleratorException) && !NativeBrain.IsOutOfMemory(ex)) { throw new ArgumentException("This sound file is damaged: " + ex.Message, ex); }
        throw new ArgumentException("This kind of sound file cannot be read here. WAV, FLAC, MP3 and Ogg Opus can.");

        bool Begins(ReadOnlySpan<byte> with) => file.AsSpan().StartsWith(with);
        static ArgumentException TooLong() => new("This sound is too long: 64 MB are the most. Send it in parts.");
    }

    /// <summary>What <see cref="WriteAsync"/> can make, besides WAV: the name OpenAI has for it, and what a program that gets it is told.</summary>
    public static readonly IReadOnlyDictionary<string, string> Kinds = new Dictionary<string, string> { ["mp3"] = "audio/mpeg", ["opus"] = "audio/ogg", ["flac"] = "audio/flac" };

    /// <summary>A file of one of the <see cref="Kinds"/>, as MP3 about a quarter of a WAV, as FLAC a third, which loses nothing. It says in itself that the speech was made by AI.</summary>
    public static async Task<byte[]> WriteAsync(string kind, float[] sound, int rate, Accelerator accelerator)
    {
        const string Program = "BrainSpawn";
        switch (kind)
        {
            case "mp3":
                using (var mp3 = new Mp3EncoderGpu(accelerator)) return await mp3.EncodeAsync(sound, channels: 1, sampleRate: rate, options: new() { BitrateKbps = 96, Id3Encoder = Program, Tags = [new("comment", Wave.MadeByAiWords)] });
            case "opus": return await OggOpusEncoder.EncodeAsync(accelerator, sound, channels: 1, sampleRate: rate, options: new() { Vendor = Program, Tags = [new("COMMENT", Wave.MadeByAiWords)] });
            case "flac":
                using (var flac = new FlacEncoderGpu(accelerator))
                    return await flac.EncodeAsync(Array.ConvertAll(sound, s => (int)MathF.Round(Math.Clamp(s, -1f, 1f) * short.MaxValue)), channels: 1, sampleRate: rate, bitsPerSample: 16, options: new() { Vendor = Program, Tags = [new("COMMENT", Wave.MadeByAiWords)] });
            default: throw new ArgumentException($"There is no sound file of the kind '{kind}'.");
        }
    }

    static async Task<(float[], int)> OpusAsync(byte[] file, Accelerator accelerator, CancellationToken stop)
    {
        const int Rate = 48_000; // what its times are counted in
        var packets = OggPacketReader.AssemblePackets(OggPageReader.EnumeratePages(file)).ToList();
        if (packets.Count < 3 || packets[0].Data is not { Length: >= 19 } head || !head.AsSpan().StartsWith("OpusHead"u8)) throw new ArgumentException("This Ogg file has no Opus sound in it. WAV, FLAC, MP3 and Ogg Opus can be read.");
        var (channels, skip, serial) = ((int)head[9], head[10] | (head[11] << 8), packets[0].BitstreamSerial);
        if (channels is < 1 or > 2) throw new ArgumentException("This sound has more than two channels.");
        using var opus = new OpusDecoderGpu(accelerator, Rate, channels);
        var parts = new List<float[]>();
        foreach (var packet in packets.Skip(2).Where(p => p.BitstreamSerial == serial))
        {
            stop.ThrowIfCancellationRequested();
            parts.Add(await opus.DecodePacketAsync(packet.Data));
        }
        var sound = new float[Math.Max(0, (parts.Sum(p => p.Length) / channels) - skip)];
        var at = -skip;
        foreach (var part in parts)
            for (var i = 0; i < part.Length / channels; i++, at++)
                if (at >= 0) sound[at] = channels == 1 ? part[i] : (part[i * 2] + part[(i * 2) + 1]) / 2;
        return (sound, Rate);
    }

    /// <param name="planar">All samples of the first channel, then all of the next one.</param>
    static float[] Mixed(float[] planar, int channels)
    {
        if (channels == 1) return planar;
        var sound = new float[planar.Length / channels];
        for (var i = 0; i < sound.Length; i++)
        {
            for (var c = 0; c < channels; c++) sound[i] += planar[(c * sound.Length) + i];
            sound[i] /= channels;
        }
        return sound;
    }
}
