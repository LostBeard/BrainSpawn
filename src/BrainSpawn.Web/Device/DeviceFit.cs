using SpawnDev.SpawnJS;
using SpawnDev.SpawnJS.JSObjects;

namespace BrainSpawn.Web.Device;

/// <summary>What the device can take, judged without loading anything.</summary>
/// <param name="CanCompute">It has WebGPU.</param>
/// <param name="Large">A PC with room for a model of about 2 GB.</param>
/// <param name="Handheld">A phone, a tablet or a headset.</param>
public sealed record Fit(bool CanCompute, bool Large, bool Handheld = false);

public sealed class DeviceFit(SpawnJSRuntime js)
{
    Task<Fit>? _fit;

    public Task<Fit> LookAsync() => _fit ??= MeasureAsync();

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
            if (adapter is null) return new(false, false);
            using var limits = adapter.Limits;
            var handheld = js.Get<string?>("navigator.userAgent") is { } agent && (agent.Contains("Mobi") || agent.Contains("Android") || agent.Contains("Quest"));
            return new(true, !handheld && (js.Get<float?>("navigator.deviceMemory") ?? 0) >= 16 && (limits.MaxBufferSize ?? 0) >= 2_000_000_000, handheld);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[device] could not be judged: {ex.Message}");
            return new(true, false); // let the user try
        }
    }
}
