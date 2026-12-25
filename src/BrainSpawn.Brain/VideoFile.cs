using SpawnDev.AI.Server;
using SpawnDev.Codecs.Video;
using SpawnDev.SpawnJS.JSObjects;

namespace BrainSpawn.Brain;

/// <summary>Makes an MP4 file (VP9) of the frames of a video, on the chip that has drawn them. In a browser the file stays outside .NET.</summary>
public sealed class VideoFile : IAiVideoEncoder
{
    public const string MediaType = "video/mp4", Ending = ".mp4";

    static readonly VideoFileEncodeOptions Options = new() { Container = VideoContainer.Mp4, Codec = VideoCodec.Vp9 };

    public async Task<AiVideoFile> EncodeAsync(AiVideoFrames frames, CancellationToken ct)
    {
        using var encoder = new VideoFileEncoderGpu(frames.Chip);
        if (!OperatingSystem.IsBrowser()) return new(MediaType, await encoder.EncodeAsync(frames.Parts, frames.Width, frames.Height, frames.FrameRate, 1, null, Options));
        using var file = await encoder.EncodeToUint8ArrayAsync(frames.Parts, frames.Width, frames.Height, frames.FrameRate, 1, null, Options);
        var buffer = file.Buffer;
        if (buffer.ByteLength == file.ByteLength) return new(MediaType, [], buffer);
        using (buffer) return new(MediaType, [], buffer.Slice(file.ByteOffset, file.ByteOffset + file.ByteLength));
    }
}
