using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using BrainSpawn.Brain;
using BrainSpawn.Hive;
using BrainSpawn.TestTools;
using ILGPU;
using ILGPU.Runtime;
using Microsoft.Playwright;
using SpawnDev.AI.Server;
using SpawnDev.ILGPU.ML;
using Xunit.Abstractions;

namespace BrainSpawn.Server.Tests;

/// <summary>Videos, as far as they go without the model of 10 GB: what is taken on, and the file that is made of the frames.</summary>
public sealed class VideoTests(ITestOutputHelper output)
{
    const string Fox = "A red fox walks through the snow";
    static readonly string? Device = Environment.GetEnvironmentVariable("BRAINSPAWN_DEVICE") is { Length: > 0 } name ? name : null;

    [Fact]
    public void Only_videos_that_can_be_made_are_taken_on()
    {
        var good = Creation.Film(Fox, 704, 480, 4, 7);
        Assert.Equal(good, Creation.Checked(good));
        Assert.Equal((97 / 24.0, $"{Fox} {good.Id[..6]}.mp4", "video/mp4", 9L), (good.Seconds, good.NameOfFile(), good.MediaType, good.Work)); // seven steps, the pixels and the file
        Assert.Equal(good, JsonSerializer.Deserialize(JsonSerializer.Serialize(good, BrainJson.Default.Creation), BrainJson.Default.Creation));
        Assert.Equal([25, 49, 73, 97, 121], Enumerable.Range(1, 5).Select(s => (int)Math.Round(Creation.Film(Fox, 704, 480, s).Seconds * 24)));
        string[] ids = [.. Enumerable.Range(0, 3).Select(_ => Guid.NewGuid().ToString("N"))];
        Assert.NotNull(Creation.Checked(good with { From = $"{ids[0]} {ids[1]}" }));
        Assert.Equal(good, Creation.Wish(good with { FileName = good.NameOfFile(), Bytes = 9 })); // made again, it is as long as before
        Assert.Equal(0, Creation.Wish(Creation.Say("Hello", NaturalVoice.Default) with { Seconds = 2 }).Seconds);
        Assert.Throws<ArgumentException>(() => Creation.Wish(good with { Seconds = 0 }));
        Creation[] bad = [good with { Width = 700 }, good with { Width = 1280, Height = 704 }, good with { Height = 0 }, good with { Seconds = 4 }, good with { Seconds = 60 }, good with { Seconds = double.NaN },
            good with { Seconds = -1 }, good with { Model = "sd-turbo" }, good with { Prompt = "" }, good with { Prompt = new string('a', Creation.LongestDescription + 1) }, good with { FileName = "fox.png" },
            good with { From = string.Join(' ', ids) }, good with { From = "../fox" }];
        Assert.All(bad, one => Assert.Null(Creation.Checked(one)));

        var asked = (good with { From = $"{ids[0]}" }).ToFilm((_, _, _) => { }, [new(8, 8, new byte[256])]);
        Assert.Equal((97, 704, 480, 7, true, true), (asked.Frames, asked.Width, asked.Height, asked.Seed, asked.First is not null, asked.Last is null));
        Assert.Null(ModelCatalogue.Filming.WrongLength(asked.Frames));
        Assert.True(ModelCatalogue.ForVideo is { Terms.Address: { } address, Needs: > 4_000_000_000 } && address.StartsWith("https://", StringComparison.Ordinal));
    }

    [Fact]
    public void Another_device_reads_the_same_wish()
    {
        var wish = Creation.Film(Fox, 704, 480, 1, 7);
        var sent = JsonSerializer.Serialize(new MakeWish(Guid.NewGuid(), wish), HiveJson.Default.MakeWish);
        output.WriteLine(sent);
        var read = JsonSerializer.Deserialize(sent, HiveJson.Default.MakeWish)!.What;
        Assert.Equal(wish, read);
        Assert.NotNull(Creation.Checked(read));
    }

    [Fact]
    public void It_says_how_far_a_video_is()
    {
        var said = new List<(long, long, string?)>();
        var asked = Creation.Film(Fox, 704, 480, 1).ToFilm((done, total, doing) => said.Add((done, total, doing)), []);
        foreach (var now in new AiVideoProgress[] { new(AiVideoStage.Reading, 0, 7), new(AiVideoStage.Loading, 0, 7), new(AiVideoStage.Drawing, 1, 7), new(AiVideoStage.Drawing, 7, 7), new(AiVideoStage.Finishing, 0, 7), new(AiVideoStage.Writing, 0, 7) }) asked.Progress!(now);
        Assert.Equal([(0, 9, "Reading your words"), (0, 9, "Getting the model ready"), (0, 9, "Drawing, step 1 of 7"), (6, 9, "Drawing, step 7 of 7"), (7, 9, "Finishing"), (8, 9, "Making the file")], said);
    }

    [Fact]
    public async Task Without_the_model_it_says_so_and_downloads_nothing()
    {
        await using var rig = await ServerRig.StartAsync(Device);
        using var window = await rig.WindowAsync();
        window.DefaultRequestHeaders.Add("Origin", window.BaseAddress!.GetLeftPart(UriPartial.Authority));
        using (var refused = await window.PostAsJsonAsync("/brain/made", Creation.Film(Fox, 704, 480, 4) with { Seconds = 4 }, BrainJson.Default.Creation)) Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        using (var taken = await window.PostAsJsonAsync("/brain/made", Creation.Film(Fox, 256, 256, 1), BrainJson.Default.Creation)) Assert.Equal(HttpStatusCode.Accepted, taken.StatusCode);
        Making failed;
        while ((failed = Assert.Single((await window.GetFromJsonAsync("/brain/made", BrainJson.Default.WorkshopState))!.Making)).State.Error is null) await Task.Delay(50);
        output.WriteLine(failed.State.Error);
        Assert.Contains("LTX-Video", failed.State.Error);
        Assert.Contains("not on this device", failed.State.Error);
        Assert.Empty(Directory.GetFiles(rig.Brain.Folder, "*", SearchOption.AllDirectories));
    }

    const int Width = 256, Height = 256, Frames = 9;

    /// <summary>A ball crosses the picture. The frames come in two parts, as the model's do.</summary>
    internal static readonly Lazy<Task<(byte[] File, string About)>> Crossing = new(async () =>
    {
        // The name of the chip is part of what is said.
        var context = NativeBrain.OfThisComputer;
        using var chip = context.Devices.FirstOrDefault(d => d.AcceleratorType.ToString().Equals(Device, StringComparison.OrdinalIgnoreCase))?.CreateAccelerator(context) ?? MLContext.CreateCpuAccelerator(context);
        var frames = Enumerable.Range(0, Frames).Select(Ball).ToList();
        using var start = chip.Allocate1D(frames.Take(5).SelectMany(f => f).ToArray());
        using var end = chip.Allocate1D(frames.Skip(5).SelectMany(f => f).ToArray());
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var file = await new VideoFile().EncodeAsync(new(chip, [start.View, end.View], Width, Height, Frames, 24), default);
        return (file.Bytes, $"{file.MediaType}, {file.Bytes.Length:N0} bytes after {clock.Elapsed.TotalSeconds:0.0} s on {chip.Name}");

        static float[] Ball(int at)
        {
            var frame = new float[3 * Width * Height];
            for (var i = 0; i < Width * Height; i++)
            {
                var (x, y) = (i % Width - 30 - 24 * at, i / Width - 128);
                (frame[3 * i], frame[3 * i + 1], frame[3 * i + 2]) = x * x + y * y < 900 ? (0.9f, 0.2f, 0.1f) : (0.1f, 0.3f + 0.4f * (i / Width) / Height, 0.7f);
            }
            return frame;
        }
    });

    [Fact]
    public async Task The_frames_become_a_file()
    {
        var (file, about) = await Crossing.Value;
        output.WriteLine(about);
        Assert.StartsWith(VideoFile.MediaType, about);
        Assert.Equal("ftyp", Encoding.ASCII.GetString(file, 4, 4));
        Assert.InRange(file.Length, 1000, Creation.Film(Fox, Width, Height, Frames / 24.0).LargestFile);
    }

    /// <summary>What the user sees: every frame is in its place, with its colours.</summary>
    [WindowFact]
    public async Task A_browser_plays_the_file()
    {
        var (file, _) = await Crossing.Value;
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync();
        var page = await browser.NewPageAsync();
        var seen = await page.EvaluateAsync<double[][]>("""
            async file => {
                const video = document.createElement('video'), wait = what => new Promise((done, wrong) => { video.addEventListener(what, done, { once: true }); video.addEventListener('error', () => wrong(new Error(video.error.message)), { once: true }); });
                video.muted = true;
                const ready = wait('loadeddata');
                video.src = URL.createObjectURL(new Blob([Uint8Array.from(atob(file), c => c.charCodeAt(0))], { type: 'video/mp4' }));
                await ready;
                const canvas = new OffscreenCanvas(video.videoWidth, video.videoHeight), paint = canvas.getContext('2d', { willReadFrequently: true }), seen = [[video.videoWidth, video.videoHeight, video.duration]];
                for (let i = 0; i < 9; i++) {
                    const there = wait('seeked');
                    video.currentTime = (i + 0.5) / 24;
                    await there;
                    let data;
                    for (let tries = 0; tries < 100; tries++) { // until there is something to draw
                        paint.drawImage(video, 0, 0);
                        data = paint.getImageData(0, 0, canvas.width, canvas.height).data;
                        if (data[3] === 255) break;
                        await new Promise(done => setTimeout(done, 20));
                    }
                    let count = 0, x = 0;
                    for (let p = 0; p < data.length; p += 4) if (data[p] > 140 && data[p + 2] < 90) { count++; x += p / 4 % canvas.width; }
                    const at = 4 * (20 * canvas.width + 128);
                    seen.push([x / count, count, data[at], data[at + 1], data[at + 2]]);
                }
                return seen;
            }
            """, Convert.ToBase64String(file));
        foreach (var one in seen) output.WriteLine(string.Join("  ", one.Select(v => v.ToString("0.###"))));
        Assert.Equal((Width, Height), ((int)seen[0][0], (int)seen[0][1]));
        Assert.Equal(Frames / 24.0, seen[0][2], 0.01);
        for (var i = 0; i < Frames; i++)
        {
            Assert.Equal(30 + 24 * i, seen[i + 1][0], 1.5);
            Assert.InRange(seen[i + 1][1], 2600, 3000); // pi x 30 x 30 = 2827
            Assert.All(new[] { 0.1, 0.3 + 0.4 * 20 / Height, 0.7 }.Zip(seen[i + 1][2..]), c => Assert.Equal(255 * c.First, c.Second, 8.0));
        }
    }
}
