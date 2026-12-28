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
