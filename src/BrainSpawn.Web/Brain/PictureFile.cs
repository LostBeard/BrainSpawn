using SpawnDev.SpawnJS;
using SpawnDev.SpawnJS.JSObjects;

namespace BrainSpawn.Web.Brain;

/// <summary>Pictures as the browser reads and writes them: every kind it can show, without a pixel going through .NET.</summary>
public static class PictureFile
{
    /// <summary>In pixels, all together. The models shrink what is larger.</summary>
    const double Most = 1024 * 1024;

    /// <summary>Any picture the browser can read, as a PNG file of a size the models work with.</summary>
    /// <exception cref="IOException">It is no such picture.</exception>
    public static async Task<(Blob Png, int Width, int Height)> ReadAsync(Blob file)
    {
        ImageBitmap picture;
        try { picture = await SpawnJSRuntime.Instance.WindowThis!.CreateImageBitmap(file); } // upright, as the camera has noted it
        catch (JSException) { throw new IOException("This browser can't open that picture. JPEG, PNG and WebP work in every browser."); }
        using (picture)
        {
            var scale = Math.Min(1, Math.Sqrt(Most / (picture.Width * (double)picture.Height)));
            var (width, height) = (Math.Max(16, (int)(picture.Width * scale)), Math.Max(16, (int)(picture.Height * scale)));
            using var canvas = new OffscreenCanvas(width, height);
            using var context = canvas.Get2DContext();
            context.JSRef!.Set("imageSmoothingQuality", "high");
            context.JSRef!.CallVoid("drawImage", picture, 0, 0, width, height);
            return (await canvas.ConvertToBlob(), width, height);
        }
    }

    /// <summary>In pixels, of a picture that is kept for a chat. The models see no more of one.</summary>
    public const int MostToSee = 4 << 20;

    /// <summary>A picture that a model is to be shown: the file as it is when the engine reads that kind and it is not too large, otherwise a new one of it.</summary>
    /// <exception cref="IOException">It is no picture that the browser can read.</exception>
    public static async Task<(byte[] File, string Type, int Width, int Height)> ToSeeAsync(Blob file, int most = MostToSee)
    {
        ImageBitmap picture;
        try { picture = await SpawnJSRuntime.Instance.WindowThis!.CreateImageBitmap(file); } // upright, as the camera has noted it
        catch (JSException) { throw new IOException("This browser can't open that picture. JPEG, PNG and WebP work in every browser."); }
        using (picture)
        {
            var scale = Math.Min(1, Math.Sqrt(most / (picture.Width * (double)picture.Height)));
            var (width, height) = (Math.Max(1, (int)(picture.Width * scale)), Math.Max(1, (int)(picture.Height * scale)));
            if (scale == 1 && file.Type is ("image/png" or "image/jpeg" or "image/webp") && await BytesAsync(file) is var same && !HasNotes(same)) return (same, file.Type, width, height);
            using var canvas = new OffscreenCanvas(width, height);
            using var context = canvas.Get2DContext();
            context.JSRef!.Set("imageSmoothingQuality", "high");
            context.JSRef!.CallVoid("drawImage", picture, 0, 0, width, height);
            using var made = await canvas.ConvertToBlob(file.Type == "image/jpeg" ? new() { Type = "image/jpeg", Quality = 0.92f } : new() { Type = "image/png" }); // a screenshot stays sharp
            return (await BytesAsync(made), made.Type, width, height);
        }

        // A camera's notes say which way is up, and not every reader follows them: after this nobody has to. They can also say where it was taken.
        static bool HasNotes(ReadOnlySpan<byte> file) => file.IndexOf("Exif\0\0"u8) >= 0 || file.IndexOf("EXIF"u8) >= 0 || file.IndexOf("eXIf"u8) >= 0;

        static async Task<byte[]> BytesAsync(Blob blob)
        {
            using var buffer = await blob.ArrayBuffer();
            return buffer.ReadBytes();
        }
    }

    /// <summary>A small one of it, as an address with everything in it: for the picture of a character.</summary>
    /// <param name="side">In pixels, of the longer side at most.</param>
    /// <exception cref="IOException">It is no picture that the browser can read.</exception>
    public static async Task<string> SmallAsync(Blob file, int side = 512)
    {
        ImageBitmap picture;
        try { picture = await SpawnJSRuntime.Instance.WindowThis!.CreateImageBitmap(file); }
        catch (JSException) { throw new IOException("This browser can't open that picture. JPEG, PNG and WebP work in every browser."); }
        using (picture)
        {
            var scale = Math.Min(1, side / (double)Math.Max(picture.Width, picture.Height));
            var (width, height) = (Math.Max(1, (int)(picture.Width * scale)), Math.Max(1, (int)(picture.Height * scale)));
            using var canvas = new OffscreenCanvas(width, height);
            using var context = canvas.Get2DContext();
            context.JSRef!.Set("imageSmoothingQuality", "high");
            context.JSRef!.CallVoid("drawImage", picture, 0, 0, width, height);
            using var made = await canvas.ConvertToBlob(new() { Type = "image/webp", Quality = 0.85f }); // a browser that can't write WebP makes a PNG
            using var buffer = await made.ArrayBuffer();
            return $"data:{made.Type};base64,{Convert.ToBase64String(buffer.ReadBytes())}";
        }
    }

    /// <summary>The pixels of several, one after the other, four bytes for each.</summary>
    public static async Task<(ArrayBuffer Pixels, List<(int Width, int Height)> Sizes)> PixelsAsync(IReadOnlyList<Blob> files)
    {
        var (parts, sizes) = (new List<Uint8ClampedArray>(), new List<(int Width, int Height)>());
        try
        {
            foreach (var file in files)
            {
                using var picture = await SpawnJSRuntime.Instance.WindowThis!.CreateImageBitmap(file);
                var (width, height) = ((int)picture.Width, (int)picture.Height);
                using var canvas = new OffscreenCanvas(width, height);
                using var context = canvas.Get2DContext();
                context.JSRef!.CallVoid("drawImage", picture, 0, 0);
                using var pixels = context.GetImageData(0, 0, width, height);
                parts.Add(pixels.Data);
                sizes.Add((width, height));
            }
            using var all = new Uint8Array(sizes.Sum(s => 4L * s.Width * s.Height));
            var at = 0L;
            foreach (var part in parts)
            {
                all.JSRef!.CallVoid("set", part, at);
                at += part.Length;
            }
            return (all.Buffer, sizes);
        }
        finally { foreach (var part in parts) part.Dispose(); }
    }
}
