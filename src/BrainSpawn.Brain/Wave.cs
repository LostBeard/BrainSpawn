using System.Buffers.Binary;

namespace BrainSpawn.Brain;

/// <summary>Sound files of one channel.</summary>
public static class Wave
{
    public const int HeaderLength = 44;

    /// <summary>What comes before the samples.</summary>
    /// <param name="length">Of the samples, in bytes.</param>
    /// <param name="floats">32 bits for each sample, as a model makes them and a browser has them. Else 16.</param>
    /// <param name="after">What follows the samples, in bytes: <see cref="MadeByAi"/>.</param>
    public static byte[] Header(long length, bool floats = false, int rate = NaturalVoice.Rate, int after = 0)
    {
        var (header, size) = (new byte[HeaderLength], (short)(floats ? 4 : 2));
        "RIFF"u8.CopyTo(header);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4), checked((uint)(HeaderLength - 8 + length + after)));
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

    /// <summary>Belongs behind the samples: it tells other programs where the voice comes from. Players pass over it.</summary>
    public static readonly byte[] MadeByAi = Comment("This speech was made by AI, with BrainSpawn.");

    static byte[] Comment(string words)
    {
        var size = words.Length + 1; // with the zero at its end
        size += size % 2;
        var chunk = new byte[20 + size];
        "LIST"u8.CopyTo(chunk);
        BinaryPrimitives.WriteInt32LittleEndian(chunk.AsSpan(4), 12 + size);
        "INFOICMT"u8.CopyTo(chunk.AsSpan(8));
        BinaryPrimitives.WriteInt32LittleEndian(chunk.AsSpan(16), size);
        System.Text.Encoding.ASCII.GetBytes(words, chunk.AsSpan(20));
        return chunk;
    }

    /// <summary>The samples of a file with one channel, each from -1 to 1, and how many there are for a second.</summary>
    /// <exception cref="ArgumentException">It is not such a file.</exception>
    public static (float[] Sound, int Rate) Read(ReadOnlySpan<byte> file)
    {
        if (file.Length < 12 || !file.StartsWith("RIFF"u8) || !file[8..].StartsWith("WAVE"u8)) throw No();
        var (format, bits, rate) = (0, 0, 0);
        for (var rest = file[12..]; rest.Length >= 8;)
        {
            var name = rest[..4];
            var size = (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(rest[4..]), rest.Length - 8);
            var chunk = rest.Slice(8, size);
            if (name.SequenceEqual("fmt "u8))
            {
                if (size < 16 || BinaryPrimitives.ReadInt16LittleEndian(chunk[2..]) != 1) throw No();
                (format, rate, bits) = (BinaryPrimitives.ReadInt16LittleEndian(chunk), BinaryPrimitives.ReadInt32LittleEndian(chunk[4..]), BinaryPrimitives.ReadInt16LittleEndian(chunk[14..]));
            }
            else if (name.SequenceEqual("data"u8))
            {
                if (rate is < 8_000 or > 192_000 || (format, bits) is not ((1, 16) or (3, 32))) throw No();
                var sound = new float[size / (bits / 8)];
                for (var i = 0; i < sound.Length; i++) sound[i] = bits == 16 ? BinaryPrimitives.ReadInt16LittleEndian(chunk[(i * 2)..]) / 32768f : BinaryPrimitives.ReadSingleLittleEndian(chunk[(i * 4)..]);
                return Array.TrueForAll(sound, float.IsFinite) ? (sound, rate) : throw No();
            }
            rest = rest[Math.Min(rest.Length, 8 + size + size % 2)..];
        }
        throw No();

        static ArgumentException No() => new("That is no sound that can be read here: a WAV file with one channel, of 16 bits or of 32 with a decimal point.");
    }

    /// <summary>16 bits for each sample.</summary>
    public static byte[] Short(float[] sound)
    {
        var bytes = new byte[sound.Length * 2];
        for (var i = 0; i < sound.Length; i++) BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(i * 2), (short)Math.Clamp(MathF.Round(sound[i] * 32767), -32768, 32767));
        return bytes;
    }
}
