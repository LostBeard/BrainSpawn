using System.Drawing;

namespace BrainSpawn.Desktop;

/// <summary>How large the window opens.</summary>
static class WindowSize
{
    /// <summary>What the pages are made for, at a scale of 100 %.</summary>
    public const int Width = 1280, Height = 860;

    /// <param name="free">The part of the screen that no taskbar covers, in its points.</param>
    /// <param name="dpi">96 is a scale of 100 %.</param>
    /// <returns>In the middle of it, and never larger than it.</returns>
    public static Rectangle On(Rectangle free, uint dpi)
    {
        var scale = Math.Max(dpi, 96) / 96.0;
        var (width, height) = (Math.Min((int)(Width * scale), free.Width), Math.Min((int)(Height * scale), free.Height));
        return new(free.Left + (free.Width - width) / 2, free.Top + (free.Height - height) / 2, width, height);
    }
}
