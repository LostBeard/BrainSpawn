using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace BrainSpawn.TestTools;

/// <summary>A 3D object for tests: a ball with stripes from pole to pole, each in another colour, as a GLB file with a PNG texture like those the model makes.</summary>
internal static class Globe
{
    const int Around = 48, Down = 24;

    /// <summary>At the poles, one of the two triangles of a square is a line.</summary>
    public const int Triangles = 2 * Around * Down;

    public static byte[] File()
    {
        var (places, corners, order) = (new MemoryStream(), new MemoryStream(), new MemoryStream());
        void Write(MemoryStream to, params float[] values) { foreach (var v in values) to.Write(BitConverter.GetBytes(v)); }
        for (var y = 0; y <= Down; y++)
        for (var x = 0; x <= Around; x++)
        {
            var (u, v) = (x / (float)Around, y / (float)Down);
            var ring = MathF.Sin(v * MathF.PI);
            Write(places, ring * MathF.Cos(u * MathF.Tau), MathF.Cos(v * MathF.PI), -ring * MathF.Sin(u * MathF.Tau));
            Write(corners, u, v);
            if (x == Around || y == Down) continue;
            var at = (uint)(y * (Around + 1) + x);
            foreach (var i in new[] { at, at + Around + 1, at + 1, at + 1, at + Around + 1, at + Around + 2 }) order.Write(BitConverter.GetBytes(i));
        }
        byte[][] parts = [places.ToArray(), places.ToArray(), corners.ToArray(), order.ToArray(), Texture()]; // of a ball around the middle, each place is its own normal
        var (views, all) = (new List<object>(), new MemoryStream());
        foreach (var part in parts)
        {
            views.Add(new { buffer = 0, byteOffset = all.Length, byteLength = part.Length });
            all.Write(part);
            while (all.Length % 4 != 0) all.WriteByte(0);
        }
        var points = (Around + 1) * (Down + 1);
        var about = JsonSerializer.SerializeToUtf8Bytes(new
        {
            asset = new { version = "2.0" }, scene = 0, scenes = new[] { new { nodes = new[] { 0 } } }, nodes = new[] { new { mesh = 0 } },
            meshes = new[] { new { primitives = new[] { new { attributes = new { POSITION = 0, NORMAL = 1, TEXCOORD_0 = 2 }, indices = 3, material = 0 } } } },
            materials = new[] { new { pbrMetallicRoughness = new { baseColorTexture = new { index = 0 }, metallicFactor = 0, roughnessFactor = 0.7 } } },
            textures = new[] { new { source = 0 } }, images = new[] { new { bufferView = 4, mimeType = "image/png" } }, buffers = new[] { new { byteLength = all.Length } }, bufferViews = views,
            accessors = new object[]
            {
                new { bufferView = 0, componentType = 5126, count = points, type = "VEC3", min = new[] { -1, -1, -1 }, max = new[] { 1, 1, 1 } }, new { bufferView = 1, componentType = 5126, count = points, type = "VEC3" },
                new { bufferView = 2, componentType = 5126, count = points, type = "VEC2" }, new { bufferView = 3, componentType = 5125, count = Triangles * 3, type = "SCALAR" },
            },
        });
        var file = new MemoryStream();
        about = [.. about, .. Enumerable.Repeat((byte)' ', (4 - about.Length % 4) % 4)];
        file.Write("glTF"u8);
        foreach (var number in new[] { 2, 28 + about.Length + (int)all.Length, about.Length }) file.Write(BitConverter.GetBytes(number));
        file.Write("JSON"u8);
        file.Write(about);
        file.Write(BitConverter.GetBytes((int)all.Length));
        file.Write("BIN\0"u8);
        all.WriteTo(file);
        return file.ToArray();
    }

    /// <summary>Eight stripes, 64 x 8 dots.</summary>
    static byte[] Texture()
    {
        (byte, byte, byte)[] colours = [(200, 40, 45), (240, 220, 60), (40, 120, 200), (245, 245, 245), (30, 140, 80), (240, 130, 30), (90, 50, 140), (30, 30, 35)];
        var dots = new MemoryStream();
        using (var packed = new ZLibStream(dots, CompressionLevel.Optimal, leaveOpen: true))
            for (var y = 0; y < 8; y++)
            {
                packed.WriteByte(0);
                for (var x = 0; x < 64; x++) { var (r, g, b) = colours[x / 8]; packed.Write([r, g, b]); }
            }
        var file = new MemoryStream();
        file.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        Part("IHDR", [0, 0, 0, 64, 0, 0, 0, 8, 8, 2, 0, 0, 0]);
        Part("IDAT", dots.ToArray());
        Part("IEND", []);
        return file.ToArray();

        void Part(string name, byte[] data)
        {
            byte[] named = [.. Encoding.ASCII.GetBytes(name), .. data];
            file.Write([(byte)(data.Length >> 24), (byte)(data.Length >> 16), (byte)(data.Length >> 8), (byte)data.Length]);
            file.Write(named);
            var crc = uint.MaxValue;
            foreach (var b in named) { crc ^= b; for (var i = 0; i < 8; i++) crc = (crc & 1) != 0 ? crc >> 1 ^ 0xEDB88320 : crc >> 1; }
            crc = ~crc;
            file.Write([(byte)(crc >> 24), (byte)(crc >> 16), (byte)(crc >> 8), (byte)crc]);
        }
    }
}
