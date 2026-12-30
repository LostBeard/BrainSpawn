using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using BrainSpawn.Brain;
using BrainSpawn.Hive;
using BrainSpawn.TestTools;
using Microsoft.Playwright;
using SpawnDev.AI;
using SpawnDev.AI.Server;

namespace BrainSpawn.Server.Tests;

public sealed partial class HiveTests
{
    /// <summary>
    /// A browser that plays the phone, which can make nothing itself, in a hive with a PC that can. What it is made from goes there, what is made comes back, and every byte is compared.
    /// The large one comes in one piece: if it went through .NET's memory in the page, that would have to grow by as much.
    /// </summary>
    [WindowFact]
    public async Task A_phone_has_the_pc_make_things_and_keeps_them()
    {
        const string Hashes = """
            async () => {
                const folder = await (await navigator.storage.getDirectory()).getDirectoryHandle('made-files'), all = [];
                for await (const [name, handle] of folder.entries()) {
                    const file = await handle.getFile(), hash = new Uint8Array(await crypto.subtle.digest('SHA-256', await file.arrayBuffer()));
                    all.push(name.slice(name.lastIndexOf('.')) + ' ' + file.size + ' ' + Array.from(hash, b => b.toString(16).padStart(2, '0')).join('').toUpperCase());
                }
                return all.sort();
            }
            """, Heap = "() => globalThis.getDotnetRuntime(0).localHeapViewU8().length";
        static string LineOf(string ending, byte[] file) => $"{ending} {file.Length} {Convert.ToHexString(SHA256.HashData(file))}";

        var film = (await VideoTests.Crossing.Value).File;
        var pixels = new byte[4 * 512 * 512];
        new Random(7).NextBytes(pixels); // so it cannot be packed: about a megabyte
        for (var i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
        var (picture, sound) = (PngEncoder.EncodeRgba(pixels, 512, 512), new byte[60_000_000]);
        new Random(8).NextBytes(sound);
        var sent = new List<byte[]>();
        var lender = new TestLender(async (wish, sources, write, report, stop) =>
        {
            report(1, 5, "Looking at it");
            lock (sent) sent.AddRange(sources.Select(s => ((Bytes)s).Data));
            if (wish.Kind != Creation.Speech)
            {
                await write(new Bytes(wish.Kind == Creation.Video ? film : picture));
                return new(wish with { Seed = 42 });
            }
            await write(new Bytes(Wave.Header(0)));
            await write(new Bytes(sound));
            return new(wish with { Seconds = sound.Length / 2.0 / NaturalVoice.Rate }, Wave.Header(sound.Length));
        });
        await using var hub = await LocalHub.StartAsync(WindowFactAttribute.Web);
        await using var pc = new Device("The PC", hub, lender: lender);
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new() { Channel = "chromium" });
        var context = await browser.NewContextAsync(new() { ColorScheme = ColorScheme.Light, ViewportSize = new() { Width = 360, Height = 740 }, IsMobile = true, HasTouch = true, DeviceScaleFactor = 2 });
        var page = await context.NewPageAsync();
        var said = new List<string>();
        page.Console += (_, m) => { lock (said) said.Add($"{m.Type}: {m.Text}"); };
        page.PageError += (_, e) => { lock (said) said.Add("error: " + e); };
        ILocatorAssertions Expect(string what) => Assertions.Expect(page.Locator(what));
        var slow = 40_000f;
        try
        {
            await page.GotoAsync(hub.Site);
            await page.Locator(".shell").WaitForAsync(new() { Timeout = 60_000 });

            // Into the hive.
            await pc.Hive.BeginAsync(pc.Name);
            await pc.Hive.InviteAsync();
            var link = pc.Hive.State.Invite!.Link;
            await page.EvaluateAsync("hash => location.hash = hash", link[link.IndexOf('#')..]);
            await page.Locator("#join #my-name").FillAsync("The phone");
            await page.Locator("#join-go").ClickAsync();
            var there = await pc.UntilAsync(s => s.Invite?.Code is not null, "a phone that wants to join");
            await Expect("#join-code").ToHaveTextAsync(there.Invite!.Code!.Insert(3, " "), new() { Timeout = slow });
            await pc.Hive.AnswerAsync(true);
            await Expect("#devices [data-device='The PC']").ToBeVisibleAsync(new() { Timeout = slow });

            // A picture.
            await page.EvaluateAsync("location.hash = '#/create'");
            await Expect("#create-where").ToHaveTextAsync("Created on The PC. The picture is saved on this device.", new() { Timeout = slow });
            await page.Locator("#create-words").FillAsync("A quiet sea in the evening");
            await page.Locator("#create-start").ClickAsync();
            await Expect(".made[data-kind=picture] .note").ToHaveTextAsync(new Regex("^FLUX.2 klein, 512 x 512, seed 42, made by The PC, "), new() { Timeout = slow });
            await Expect(".made[data-kind=picture] img").ToHaveJSPropertyAsync("naturalWidth", 512, new() { Timeout = slow });
            Assert.Equal([LineOf(".png", picture)], await page.EvaluateAsync<string[]>(Hashes));
            await ShotAsync("create-elsewhere-phone");

            // A video that begins with it: the picture goes to the PC.
            await page.EvaluateAsync("location.hash = '#/library'");
            await page.Locator(".made[data-kind=picture] [aria-label='Make a video starting with this picture']").ClickAsync();
            await Expect("#create-where").ToHaveTextAsync("Created on The PC. The video is saved on this device.");
            await page.Locator("#create-words").FillAsync("The sea gets rough");
            await page.Locator("#create-start").ClickAsync();
            await Expect(".made[data-kind=video] .note").ToHaveTextAsync(new Regex("^LTX-Video, .*made by The PC, "), new() { Timeout = slow });
            lock (sent) Assert.Equal(LineOf("", picture), LineOf("", Assert.Single(sent)));
            await page.WaitForFunctionAsync("document.querySelector('.made[data-kind=video] video').readyState > 0");
            await page.EvaluateAsync("location.hash = '#/library'");
            await ShotAsync("library-elsewhere-phone");

            // Twenty minutes of sound.
            await page.EvaluateAsync("location.hash = '#/create'");
            await page.Locator("#make-speech").ClickAsync();
            await Expect("#create-where").ToHaveTextAsync("Created on The PC. The audio is saved on this device.");
            await page.Locator("#create-text").FillAsync(string.Join(' ', Enumerable.Repeat("The sea is quiet in the evening.", 40)));
            var (before, clock) = (await page.EvaluateAsync<long>(Heap), Stopwatch.StartNew());
            await page.Locator("#create-start").ClickAsync();
            await Expect(".made[data-kind=speech] .note").ToContainTextAsync("20:50, made by The PC", new() { Timeout = 90_000 });
            var grown = await page.EvaluateAsync<long>(Heap) - before;
            output.WriteLine($"{sound.Length / 1e6:0} MB in {clock.Elapsed.TotalSeconds:0.0} s; .NET's memory in the page: {before / 1e6:0} MB, and {grown / 1e6:0.0} MB more after it");
            byte[] whole = [.. Wave.Header(sound.Length), .. sound];
            string[] all = [LineOf(".mp4", film), LineOf(".png", picture), LineOf(".wav", whole)];
            Assert.Equal(all, await page.EvaluateAsync<string[]>(Hashes));
            Assert.InRange(grown, 0, before / 5 + 65_536); // that memory grows by a fifth at a time, and one step says nothing. The sound would need two

            // What it has got stays without the PC.
            await pc.Hive.StopAsync();
            await page.ReloadAsync();
            await page.Locator(".shell").WaitForAsync(new() { Timeout = 60_000 });
            await page.EvaluateAsync("location.hash = '#/library'");
            await Expect("#library .made").ToHaveCountAsync(3, new() { Timeout = slow });
            Assert.Equal(all, await page.EvaluateAsync<string[]>(Hashes));
            lock (said) Assert.DoesNotContain(said, line => line.StartsWith("error"));
        }
        catch (Exception ex) when (ex is not Xunit.Sdk.XunitException) { lock (said) throw new InvalidOperationException($"{ex.Message}\n--- The page\n{string.Join('\n', said.TakeLast(40))}\n--- The PC\n{string.Join('\n', pc.Log.TakeLast(30))}", ex); }

        async Task ShotAsync(string name)
        {
            if (Environment.GetEnvironmentVariable("BRAINSPAWN_SHOTS") is { Length: > 0 } folder) await page.ScreenshotAsync(new() { Path = Path.Combine(Directory.CreateDirectory(folder).FullName, name + ".png") });
        }
    }
}
