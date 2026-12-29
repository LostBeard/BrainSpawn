using System.Collections;
using System.Reflection;
using BrainSpawn.Hive;
using BrainSpawn.TestTools;

namespace BrainSpawn.Server.Tests;

public sealed partial class HiveTests
{
    /// <summary>
    /// The hub is away for a minute, as when its computer restarts, and both devices start again meanwhile. With RTC 2.5.28 a device waited longer and longer between its attempts, and stayed away for minutes
    /// after the hub was back (Seven, 2026-12-29).
    /// </summary>
    [Fact]
    public async Task After_an_outage_of_the_hub_they_find_each_other_soon()
    {
        var hub = await LocalHub.StartAsync();
        try
        {
            await using var pc = new Device("The PC", hub);
            await using var laptop = new Device("The laptop", hub);
            await LetInAsync(pc, laptop);

            var port = new Uri(hub.Address).Port;
            await hub.DisposeAsync();
            await laptop.StopAsync();
            await pc.StopAsync();
            pc.Start();
            laptop.Start();
            await Task.Delay(TimeSpan.FromMinutes(1));
            Assert.Equal((false, false), (pc.Sees(laptop)!.Here, laptop.Sees(pc)!.Here)); // or the hub was not needed, and this shows nothing

            hub = await LocalHub.StartAsync(port: port);
            var back = Pulse.Ran;
            await Task.WhenAll(pc.UntilAsync(_ => pc.Sees(laptop) is { Here: true }, "the laptop again"), laptop.UntilAsync(_ => laptop.Sees(pc) is { Here: true }, "the PC again")); // within 40 s
            output.WriteLine($"Together again {(Pulse.Ran - back) / 1000.0:0.0} s after the hub was back.");
        }
        finally { await hub.DisposeAsync(); }
    }

    /// <summary>A connection can change its way while it is open. No relay runs here, so the page starts with the wrong word, and the next look at the real connection corrects it.</summary>
    [Fact]
    public async Task How_a_device_is_connected_is_looked_at_again()
    {
        await using var hub = await LocalHub.StartAsync();
        await using var pc = new Device("The PC", hub);
        await using var laptop = new Device("The laptop", hub);
        pc.Hive.LooksAtRoutes = TimeSpan.FromSeconds(1);
        await LetInAsync(pc, laptop);
        Assert.False(pc.Sees(laptop)!.Relayed);

        var near = ((IDictionary)typeof(HiveHome).GetField("_near", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(pc.Hive)!)[pc.Sees(laptop)!.Id]!;
        near.GetType().GetProperty("Relayed")!.SetValue(near, true);
        var version = pc.Hive.State.Version;
        await pc.UntilAsync(s => s.Version != version && pc.Sees(laptop) is { Here: true, Relayed: false }, "another look at the connection");
    }
}
