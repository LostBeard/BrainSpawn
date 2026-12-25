using System.Text.Json;

namespace BrainSpawn.TestTools;

/// <summary>What a GLB file holds, roughly: enough to see whether two objects look alike.</summary>
/// <param name="Widths">How wide it is at each of 24 heights, from left to right and from front to back.</param>
internal sealed record Outline(int Triangles, float[] Widths)
{
    const int Heights = 24;

    public static Outline Of(byte[] glb)
    {
        var length = BitConverter.ToInt32(glb, 12);
        using var about = JsonDocument.Parse(glb.AsMemory(20, length));
        var part = about.RootElement.GetProperty("meshes")[0].GetProperty("primitives")[0];
        JsonElement Accessor(JsonElement index) => about.RootElement.GetProperty("accessors")[index.GetInt32()];
        var places = Accessor(part.GetProperty("attributes").GetProperty("POSITION"));
        var view = about.RootElement.GetProperty("bufferViews")[places.GetProperty("bufferView").GetInt32()];
        static int Number(JsonElement of, string name, int otherwise) => of.TryGetProperty(name, out var value) ? value.GetInt32() : otherwise;
        var (from, step) = (28 + length + Number(view, "byteOffset", 0) + Number(places, "byteOffset", 0), Number(view, "byteStride", 12));
        var points = Enumerable.Range(0, places.GetProperty("count").GetInt32()).Select(i => (X: At(i, 0), Y: At(i, 1), Z: At(i, 2))).ToList();
        float At(int point, int axis) => BitConverter.ToSingle(glb, from + point * step + axis * 4);
        var (low, high) = (points.Min(p => p.Y), points.Max(p => p.Y));
        var widths = new float[2 * Heights];
        foreach (var layer in points.GroupBy(p => Math.Min(Heights - 1, (int)((p.Y - low) / (high - low) * Heights))))
            (widths[2 * layer.Key], widths[2 * layer.Key + 1]) = (layer.Max(p => p.X) - layer.Min(p => p.X), layer.Max(p => p.Z) - layer.Min(p => p.Z));
        return new(Accessor(part.GetProperty("indices")).GetProperty("count").GetInt32() / 3, widths);
    }

    /// <summary>The largest difference of their widths.</summary>
    public float From(Outline other) => Widths.Zip(other.Widths).Max(w => Math.Abs(w.First - w.Second));
}
