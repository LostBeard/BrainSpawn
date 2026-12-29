using Microsoft.Playwright;

namespace BrainSpawn.Web.Tests;

/// <summary>Pictures with a known content, drawn by the browser: a shape in one color on white.</summary>
public static class DrawnPicture
{
    public static async Task<FilePayload> OfAsync(IPage page, string color, string type = "image/png", int width = 640, int height = 480) => new()
    {
        Name = color + "." + type.Split('/')[1], MimeType = type,
        Buffer = Convert.FromBase64String(await page.EvaluateAsync<string>("""
            async ([color, type, width, height]) => {
                const canvas = new OffscreenCanvas(width, height), paint = canvas.getContext('2d');
                paint.fillStyle = 'white'; paint.fillRect(0, 0, width, height);
                paint.fillStyle = color; paint.beginPath(); paint.arc(width / 2, height / 2, height / 3, 0, 7); paint.fill();
                const bytes = new Uint8Array(await (await canvas.convertToBlob({ type, quality: .9 })).arrayBuffer());
                let text = ''; for (let i = 0; i < bytes.length; i += 8192) text += String.fromCharCode(...bytes.subarray(i, i + 8192));
                return btoa(text);
            }
            """, new object[] { color, type, width, height })),
    };
}
