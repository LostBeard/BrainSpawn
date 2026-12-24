using System.Buffers.Binary;

namespace BrainSpawn.Brain;

/// <summary>Sound files of one channel.</summary>
public static class Wave
{
    public const int HeaderLength = 44;

    /// <summary>What comes before the samples.</summary>
    /// <param name="length">Of the samples, in bytes.</param>
    /// <param name="floats">32 bits for each sample, as a model makes them and a browser has them. Else 16.</param>
    public static byte[] Header(long length, bool floats = false, int rate = NaturalVoice.Rate)
    {
        var (header, size) = (new byte[HeaderLength], (short)(floats ? 4 : 2));
        "RIFF"u8.CopyTo(header);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4), checked((uint)(HeaderLength - 8 + length)));
        "WAVEfmt "u8.CopyTo(header.AsSpan(8));
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(16), 16);
        BinaryPrimitives.WriteInt16LittleEndian(header.AsSpan(20), (short)(floats ? 3 : 1));
        BinaryPrimitives.WriteInt16LittleEndian(header.AsSpan(22), 1); // one channel
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(24), rate);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(28), rate * size);
        BinaryPrimitives.WriteInt16LittleEndian(header.AsSpan(32), size);
        BinaryPrimitives.WriteInt16LittleEndian(header.AsSpan(34), (short)(size * 8));
        "data"u8.CopyTo(header.AsSpan(36));
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(40), (uint)length);
        return header;
    }

    /// <summary>16 bits for each sample.</summary>
    public static byte[] Short(float[] sound)
    {
        var bytes = new byte[sound.Length * 2];
        for (var i = 0; i < sound.Length; i++) BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(i * 2), (short)Math.Clamp(MathF.Round(sound[i] * 32767), -32768, 32767));
        return bytes;
    }
}
