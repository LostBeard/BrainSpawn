using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace BrainSpawn.TestTools;

/// <summary>PNG files that are made to hurt whoever reads them.</summary>
internal static class HarmfulPng
{
    /// <summary>A picture like any other, but the table in its metadata says that it goes on where it begins. Whoever follows that never comes back.</summary>
    public static byte[] EndlessTable() => Png(16, 16, Rows(16, 16), ("eXIf", [.. "II*\0"u8, 8, 0, 0, 0, 1, 0, 0x69, 0x87, 4, 0, 1, 0, 0, 0, 8, 0, 0, 0, 0, 0, 0, 0]));

    /// <summary>One of its parts says that it is almost 2 GB long.</summary>
    public static byte[] LongPart()
    {
        var file = Png(16, 16, Rows(16, 16), ("tEXt", new byte[40]));
        var at = file.AsSpan().IndexOf("tEXt"u8) - 4;
        BinaryPrimitives.WriteInt32BigEndian(file.AsSpan(at), 0x7FFFFFF0);
        return file;
    }

    /// <summary>Its head says a size whose bytes are 0 in 32 bits.</summary>
    public static byte[] Huge() => Png(65536, 65536, Rows(16, 16));

    /// <summary>A small picture whose rows go on and on once they are unpacked.</summary>
    public static byte[] Bomb(int bytes) => Png(16, 16, new byte[bytes]);

    static byte[] Rows(int width, int height) => new byte[(width * 4 + 1) * height];

    static byte[] Png(int width, int height, byte[] rows, params (string Kind, byte[] Data)[] more)
    {
        var head = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(head, width);
        BinaryPrimitives.WriteInt32BigEndian(head.AsSpan(4), height);
        (head[8], head[9]) = (8, 6);
        using var packed = new MemoryStream();
        using (var zlib = new ZLibStream(packed, CompressionLevel.SmallestSize, leaveOpen: true)) zlib.Write(rows);
        using var file = new MemoryStream();
        file.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        foreach (var (kind, data) in more.Prepend(("IHDR", head)).Append(("IDAT", packed.ToArray())).Append(("IEND", [])))
        {
            Span<byte> number = stackalloc byte[4];
            byte[] body = [.. Encoding.ASCII.GetBytes(kind), .. data];
            BinaryPrimitives.WriteInt32BigEndian(number, data.Length);
            file.Write(number);
            file.Write(body);
            BinaryPrimitives.WriteUInt32BigEndian(number, Crc(body));
            file.Write(number);
        }
        return file.ToArray();
    }

    static uint Crc(byte[] data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var one in data)
        {
            crc ^= one;
            for (var i = 0; i < 8; i++) crc = (crc & 1) != 0 ? 0xEDB88320u ^ crc >> 1 : crc >> 1;
        }
        return ~crc;
    }
}
