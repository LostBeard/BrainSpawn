using System.Runtime.InteropServices;
using Microsoft.Playwright;

namespace BrainSpawn.Web.Tests;

/// <summary>The real model, on whatever chip the test's browser has. It downloads 154 MB, so it runs only when asked for: BRAINSPAWN_HEAR=1, or with this machine's own chip.</summary>
public sealed class HearsFactAttribute : FactAttribute
{
    public HearsFactAttribute() { if (Environment.GetEnvironmentVariable("BRAINSPAWN_HEAR") is null && Environment.GetEnvironmentVariable("BRAINSPAWN_GPU") is not ("real" or "strong")) Skip = "Downloads Whisper: BRAINSPAWN_HEAR=1"; }
}

/// <summary>A recording becomes a text in the browser. A voice says "Good morning. The bread is ready.", first on the left and half a minute later on the right.</summary>
public sealed class TranscribeTests(Site site) : IClassFixture<Site>
{
    const int Rate = 24_000;

    /// <summary>A WAV file with 16 bits for each sample.</summary>
    static byte[] Wave(short[] sound, short channels)
    {
        using var file = new MemoryStream();
        using var to = new BinaryWriter(file);
        to.Write("RIFF"u8); to.Write(36 + (sound.Length * 2)); to.Write("WAVEfmt "u8); to.Write(16);
        to.Write((short)1); to.Write(channels); to.Write(Rate); to.Write(Rate * channels * 2); to.Write((short)(channels * 2)); to.Write((short)16);
        to.Write("data"u8); to.Write(sound.Length * 2); to.Write(MemoryMarshal.AsBytes(sound.AsSpan()));
        return file.ToArray();
    }

    static FilePayload Interview()
    {
        var bread = MemoryMarshal.Cast<byte, short>(File.ReadAllBytes(Path.Combine(Site.RepositoryRoot(), "tests", "sounds", "bread.wav")).AsSpan(44)).ToArray();
        var both = new short[2 * 45 * Rate];
        for (var i = 0; i < bread.Length; i++) (both[2 * i], both[(2 * ((31 * Rate) + i)) + 1]) = (bread[i], bread[i]);
        return new() { Name = "The baker.wav", MimeType = "audio/wav", Buffer = Wave(both, 2) };
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task It_reads_the_file_before_it_asks_for_a_download(bool phone)
    {
        await using var app = await AppRig.OpenAsync(site, "transcribe", phone ? ColorScheme.Light : ColorScheme.Dark, phone ? 360 : 1280, phone ? 740 : 860, phone);
        var page = app.Page;
        await app.GiveRoomAsync(2_000_000_000);
        var asked = new List<string>();
        page.Context.Request += (_, r) => { lock (asked) if (r.Url.Contains("whisper")) asked.Add(r.Url); };
        await Assertions.Expect(page.Locator("#transcribe-start")).ToBeDisabledAsync();
        await page.Locator("#transcribe-files").SetInputFilesAsync(new FilePayload { Name = "notes.mp3", MimeType = "audio/mpeg", Buffer = "No sound at all"u8.ToArray() });
        await page.Locator("#transcribe-start").ClickAsync();
        await Assertions.Expect(page.Locator("#transcribe-error")).ToContainTextAsync("No sound could be read from this file.");
        await page.Locator("#transcribe-files").SetInputFilesAsync(new FilePayload { Name = "silence.wav", MimeType = "audio/wav", Buffer = Wave(new short[2 * Rate], 1) });
        await page.Locator("#transcribe-start").ClickAsync();
        await Assertions.Expect(page.Locator("#transcribe-state")).ToHaveTextAsync("Nothing can be heard in this file.");
        await Assertions.Expect(page.Locator("#consent")).ToHaveCountAsync(0);

        await page.Locator("#transcribe-files").SetInputFilesAsync(Interview());
        await page.Locator("#transcribe-start").ClickAsync();
        await Assertions.Expect(page.Locator("#consent-title")).ToHaveTextAsync("Download Whisper tiny (154 MB)?");
        await app.ShotAsync("transcribe-ask" + (phone ? "-phone" : ""));
        Assert.True(await page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= innerWidth"));
        lock (asked) Assert.Empty(asked);
        app.AssertClean();
    }

    [HearsFact]
    public async Task What_is_said_becomes_a_text_with_times()
    {
        const string Said = "Good morning, the bread is ready.";
        await using var app = await AppRig.OpenOnDiskAsync(site);
        var page = app.Page;
        await page.EvaluateAsync("location.hash = '#/transcribe'");
        await page.Locator("#transcribe-files").SetInputFilesAsync(Interview());
        await page.Locator("#transcribe-language").SelectOptionAsync("en");
        await page.Locator("#transcribe-start").ClickAsync();
        await page.Locator("#agree").ClickAsync();
        await Assertions.Expect(page.Locator("#transcribe-text").Or(page.Locator("#transcribe-error"))).ToBeVisibleAsync(new() { Timeout = 400_000 });
        await app.ShotAsync("transcribe-first");
        await Assertions.Expect(page.Locator(".said span")).ToHaveTextAsync([Said, Said], new() { Timeout = 300_000 }); // the second one is heard on the other side
        await Assertions.Expect(page.Locator(".said .time")).ToHaveTextAsync(["0:01", "0:32"]);
        await Assertions.Expect(page.Locator("#transcribe-start")).ToBeVisibleAsync();
        await app.ShotAsync("transcribe-done");
        await page.Locator(".said .time").Last.ClickAsync();
        await page.WaitForFunctionAsync("document.querySelector('#transcribe-player').currentTime > 30.5");
        foreach (var (kind, start) in new[] { ("srt", "1\n00:00:0"), ("vtt", "WEBVTT\n\n00:00:0") })
        {
            var saved = await page.RunAndWaitForDownloadAsync(() => page.Locator("#transcribe-" + kind).ClickAsync());
            Assert.Equal("The baker." + kind, saved.SuggestedFilename);
            var subtitles = await System.IO.File.ReadAllTextAsync(await saved.PathAsync());
            Assert.StartsWith(start, subtitles);
            Assert.Contains("\n00:00:3", subtitles); // the second one, half a minute later
            Assert.Equal(2, subtitles.Split("bread is ready").Length - 1);
        }
        await page.Locator("#transcribe-times").UncheckAsync();
        await Assertions.Expect(page.Locator("#transcribe-text p")).ToHaveTextAsync([Said, Said]);
        await page.Locator("#transcribe-ask").ClickAsync();
        await Assertions.Expect(page.Locator("[data-file='The baker.txt']")).ToBeVisibleAsync(); // a new chat has it as a file
        await app.ShotAsync("transcribe-chat");
        await page.EvaluateAsync("location.hash = '#/transcribe'");
        await Assertions.Expect(page.Locator(".said")).ToHaveCountAsync(2); // it is still there
        app.AssertClean();
    }
}
