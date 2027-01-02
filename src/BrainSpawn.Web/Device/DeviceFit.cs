using SpawnDev.SpawnJS;
using SpawnDev.SpawnJS.JSObjects;

namespace BrainSpawn.Web.Device;

/// <summary>What the device can take, judged without loading anything.</summary>
/// <param name="CanCompute">It has WebGPU.</param>
/// <param name="Large">A PC with room for a model of about 2 GB.</param>
/// <param name="Handheld">A phone, a tablet or a headset.</param>
/// <param name="Most">What a model may need here at most, in bytes as <see cref="BrainSpawn.Brain.ModelInfo.MemoryWith"/> estimates it. 0: not known.</param>
/// <param name="NoChip">The browser has WebGPU, and nothing for it to run on.</param>
/// <param name="Crawls">Without WebGPU, models can run all the same: with WebGL, or on the processor in a page that may use threads.</param>
public sealed record Fit(bool CanCompute, bool Large, bool Handheld = false, long Most = 0, bool NoChip = false, bool Crawls = false);

public sealed class DeviceFit(SpawnJSRuntime js)
{
    Task<Fit>? _fit;

    /// <summary>
    /// An iPhone ends a page that takes more than about 1.9 GB of graphics memory, and the library stops at 1,152 MB to be safe (measured on iPhone 14, 17 and 17 Pro, 2027-01-01). Qwen3 0.6B took up to
    /// 1,091 MB there, and is estimated at 1,219: so this is about an eighth more, or it would be doubted although it works.
    /// </summary>
    const long OnAPhoneOfApple = 1_300_000_000;

    /// <summary>
    /// Without a graphics chip the processor has to do it, in the page's own memory. On a Galaxy S24 with 8 GB SmolLM2 360M answered, and Chrome ended the page with Qwen3 0.6B (Data, 2027-01-02). They are
    /// estimated at 0.8 and 1.7 GB. The line between them is a guess.
    /// </summary>
    const long OnAProcessor = 1_000_000_000;

    static bool HasWebGL()
    {
        try
        {
            using var canvas = new OffscreenCanvas(1, 1);
            using var context = canvas.GetWebGL2Context();
            return context is not null;
        }
        catch (Exception ex) { Console.WriteLine($"[device] no WebGL: {ex.Message}"); return false; }
    }

    public Task<Fit> LookAsync() => _fit ??= MeasureAsync();

    /// <summary>Null until it has been looked at.</summary>
    public Fit? Known => _fit is { IsCompletedSuccessfully: true } done ? done.Result : null;

    /// <summary>
    /// Browsers do not tell how much graphics memory there is. What they do tell: the largest buffer, the memory of the machine (Chromium only, in
    /// steps), and whether it is a phone, tablet or headset. In doubt the small model is chosen: it works in more places, and a larger one is one click away.
    /// </summary>
    async Task<Fit> MeasureAsync()
    {
        try
        {
            using var navigator = new Navigator();
            using var gpu = js.Get<GPU?>("navigator.gpu");
            using var adapter = gpu is null ? null : await gpu.RequestAdapter();
            var handheld = js.Get<string?>("navigator.userAgent") is { } agent && (agent.Contains("Mobi") || agent.Contains("Android") || agent.Contains("Quest"));
            // An iPad says that it is a Mac. No Mac has a screen that is touched.
            var apple = js.Get<string?>("navigator.userAgent") is { } name && (name.Contains("iPhone") || name.Contains("iPad") || name.Contains("Macintosh") && js.Get<int?>("navigator.maxTouchPoints") > 1);
            if (adapter is null) return new(false, false, handheld || apple, handheld || apple ? OnAProcessor : 0, NoChip: gpu is not null, Crawls: js.Get<bool?>("crossOriginIsolated") == true || HasWebGL());
            using var limits = adapter.Limits;
            return new(true, !handheld && !apple && (js.Get<float?>("navigator.deviceMemory") ?? 0) >= 16 && (limits.MaxBufferSize ?? 0) >= 2_000_000_000, handheld || apple, apple ? OnAPhoneOfApple : 0);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[device] could not be judged: {ex.Message}");
            return new(true, false); // let the user try
        }
    }
}
