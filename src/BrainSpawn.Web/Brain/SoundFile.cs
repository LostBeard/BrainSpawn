using BrainSpawn.Brain;
using SpawnDev.SpawnJS.JSObjects;

namespace BrainSpawn.Web.Brain;

/// <summary>Sound files, read by the browser and kept outside .NET.</summary>
public static class SoundFile
{
    /// <summary>The first channel of a file, brought to this many samples for a second. They are the caller's own.</summary>
    public static async Task<Float32Array> ReadAsync(Blob file, int rate)
    {
        using var bytes = await file.ArrayBuffer();
        using var offline = new OfflineAudioContext(1, 1, rate); // decoding brings the sound to its rate
        using var sound = await offline.DecodeAudioData(bytes);
        using var channel = sound.GetChannelData(0);
        return channel.Slice(); // it can be handed over to a worker
    }

    public static async Task<Float32Array> ReadAsync(IPiece file, int rate)
    {
        if (file is BlobPiece blob) return await ReadAsync(blob.Data, rate);
        using var ours = new Blob([((ArrayPiece)file).Data]);
        return await ReadAsync(ours, rate);
    }

    /// <summary>A file with one channel of these samples.</summary>
    public static Blob Write(Float32Array sound, int rate)
    {
        using var header = new Uint8Array(Wave.Header(sound.ByteLength, floats: true, rate));
        return new([header, sound], new BlobOptions { Type = "audio/wav" });
    }
}
