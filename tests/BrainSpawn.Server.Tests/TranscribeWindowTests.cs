using System.Runtime.InteropServices;
using BrainSpawn.Brain;
using Microsoft.Playwright;

namespace BrainSpawn.Server.Tests;

/// <summary>A recording becomes a text, on the real page with the real model. A voice says "Good morning. The bread is ready.", first on the left and half a minute later on the right.</summary>
public sealed class TranscribeWindowTests(Xunit.Abstractions.ITestOutputHelper output)
{
    static string? Device => Environment.GetEnvironmentVariable("BRAINSPAWN_DEVICE") is { Length: > 0 } name ? name : null;

    /// <summary>Needs a graphics chip too: on the processor the app does not offer the model.</summary>
    sealed class HearsFactAttribute : FactAttribute
    {
        public HearsFactAttribute() => Skip = ModelsFactAttribute.Folder is not { Length: > 0 } ? "Needs a real model: set BRAINSPAWN_TEST_MODELS to a models folder with Whisper tiny" : Device == "cpu" ? "Needs a graphics chip" : WindowFactAttribute.WhyNot;
    }

    [WindowFact]
    public async Task On_a_processor_the_page_says_that_it_cannot()
    {
        await using var window = await ToyWindow.OpenAsync(output, "transcribe", instead: state => state with { Models = [.. state.Models.Where(m => m.Name != ModelCatalogue.ForListening.Name)] });
        await Assertions.Expect(window.Page.Locator("#transcribe-impossible")).ToContainTextAsync("It needs a graphics chip that BrainSpawn can use.");
        await Assertions.Expect(window.Page.Locator("#transcribe-start")).ToBeDisabledAsync();
        window.AssertClean();
    }

    const int Rate = 24_000;
    const string Said = "Good morning, the bread is ready.";

    static byte[] Interview()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(folder!.FullName, "BrainSpawn.slnx"))) folder = folder.Parent;
        var bread = MemoryMarshal.Cast<byte, short>(File.ReadAllBytes(Path.Combine(folder.FullName, "tests", "sounds", "bread.wav")).AsSpan(Wave.HeaderLength)).ToArray();
        var both = new short[2 * 45 * Rate];
        for (var i = 0; i < bread.Length; i++) (both[2 * i], both[(2 * ((31 * Rate) + i)) + 1]) = (bread[i], bread[i]);
        var header = Wave.Header(both.Length * 2L, rate: Rate);
        header[22] = 2; // channels
        header[32] = 4; // bytes for both
        BitConverter.TryWriteBytes(header.AsSpan(28), Rate * 4);
        return [.. header, .. MemoryMarshal.AsBytes(both.AsSpan())];
    }

    [HearsFact]
    public Task In_a_window() => RunAsync(false);

    [HearsFact]
    public Task On_a_small_screen() => RunAsync(true);

    static async Task RunAsync(bool small)
    {
        var folder = Path.Combine(Path.GetTempPath(), "brainspawn-test-" + Guid.NewGuid().ToString("N"));
        var said = new List<string>();
        await using var brain = new NativeBrain(ModelsFactAttribute.Folder!, _ => { }, Device);
        var server = await AppServer.StartAsync(WindowFactAttribute.Web, new DataFolder(folder), new ServerRig.Desktop(), brain: brain);
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new() { Channel = "chromium", Args = ["--mute-audio"] });
        var page = await (await browser.NewContextAsync(new() { ColorScheme = small ? ColorScheme.Light : ColorScheme.Dark, ViewportSize = new() { Width = small ? 360 : 1280, Height = small ? 740 : 860 } })).NewPageAsync();
        page.PageError += (_, e) => { lock (said) said.Add(e); };
        async Task ShotAsync(string name) { if (Environment.GetEnvironmentVariable("BRAINSPAWN_SHOTS") is { Length: > 0 } shots) await page.ScreenshotAsync(new() { Path = Path.Combine(shots, $"{name}-{(small ? "small" : "desktop")}.png"), FullPage = true }); }
        try
        {
            await page.GotoAsync(server.WindowAddress);
            await page.Locator(".shell").WaitForAsync(new() { Timeout = 60_000 });
            await page.EvaluateAsync("location.hash = '#/transcribe'");
            await Assertions.Expect(page.Locator("#transcribe-start")).ToBeDisabledAsync();
            await page.Locator("#transcribe-files").SetInputFilesAsync(new FilePayload { Name = "notes.mp3", MimeType = "audio/mpeg", Buffer = "No sound at all"u8.ToArray() });
            await page.Locator("#transcribe-start").ClickAsync();
            await Assertions.Expect(page.Locator("#transcribe-error")).ToContainTextAsync("No sound could be read from this file.");

            await page.Locator("#transcribe-files").SetInputFilesAsync(new FilePayload { Name = "The baker.wav", MimeType = "audio/wav", Buffer = Interview() });
            await Assertions.Expect(page.Locator("#transcribe-file")).ToHaveTextAsync("The baker.wav");
            await page.Locator("#transcribe-language").SelectOptionAsync("en");
            await page.Locator("#transcribe-start").ClickAsync();
            // In a folder where the model is not complete yet, it asks.
            await Assertions.Expect(page.Locator("#agree").Or(page.Locator(".said").First)).ToBeVisibleAsync(new() { Timeout = 120_000 });
            if (await page.Locator("#agree").IsVisibleAsync()) { await ShotAsync("transcribe-agree"); await page.Locator("#agree").ClickAsync(); }
            await Assertions.Expect(page.Locator(".said")).ToHaveCountAsync(2, new() { Timeout = 180_000 });
            await Assertions.Expect(page.Locator("#transcribe-start")).ToBeVisibleAsync();
            await ShotAsync("transcribe");
            Assert.Equal([Said, Said], await page.Locator(".said span").AllInnerTextsAsync()); // the second one is heard on the other side
            Assert.Equal(["0:01", "0:32"], await page.Locator(".said .time").AllInnerTextsAsync());
            await page.Locator(".said .time").Last.ClickAsync();
            await page.WaitForFunctionAsync("document.querySelector('#transcribe-player').currentTime > 30.5");
            await page.Locator("#transcribe-times").UncheckAsync();
            Assert.Equal([Said, Said], await page.Locator("#transcribe-text p").AllInnerTextsAsync());
            Assert.True(await page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= innerWidth"));

            var saved = await page.RunAndWaitForDownloadAsync(() => page.Locator("#transcribe-save").ClickAsync());
            Assert.Equal("The baker.txt", saved.SuggestedFilename);
            Assert.Equal($"{Said}\n\n{Said}", await File.ReadAllTextAsync(await saved.PathAsync()));

            // What was heard wrong: one line, a name everywhere, and a line that nobody said.
            await page.Locator("#transcribe-correct").ClickAsync();
            var lines = page.Locator(".said textarea");
            await Assertions.Expect(lines).ToHaveCountAsync(2);
            await lines.First.FillAsync("  Good morning, Ann,\nthe bread is ready. ");
            await page.Locator("#transcribe-find").FillAsync("BREAD");
            await page.Locator("#transcribe-with").FillAsync("rye bread");
            await page.Locator("#transcribe-everywhere").ClickAsync();
            await Assertions.Expect(page.Locator("#transcribe-replaced")).ToHaveTextAsync("Replaced in 2 places.");
            await ShotAsync("transcribe-correct");
            Assert.True(await page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= innerWidth"));
            await page.Locator("#transcribe-correct").ClickAsync();
            await page.Locator("#transcribe-times").CheckAsync();
            Assert.Equal(["Good morning, Ann, the rye bread is ready.", "Good morning, the rye bread is ready."], await page.Locator(".said span").AllInnerTextsAsync());
            var subtitles = await page.RunAndWaitForDownloadAsync(() => page.Locator("#transcribe-srt").ClickAsync());
            Assert.Contains("the rye bread", await File.ReadAllTextAsync(await subtitles.PathAsync()));

            await page.Locator("#transcribe-translate").ClickAsync();
            await Assertions.Expect(page.Locator("#translate-file")).ToHaveTextAsync("The baker.srt");
            await Assertions.Expect(page.Locator("#translate-from")).ToHaveValueAsync("en");
            await Assertions.Expect(page.Locator("#translate-text")).ToHaveValueAsync(new System.Text.RegularExpressions.Regex(@"^1\n00:00:01,\d{3} --> 00:00:0\d,\d{3}\nGood morning, Ann,"));
            await ShotAsync("transcribe-translate");
            await page.EvaluateAsync("location.hash = '#/transcribe'");

            await page.Locator("#transcribe-ask").ClickAsync();
            await Assertions.Expect(page.Locator("main")).ToContainTextAsync("The baker.txt"); // a new chat has it as a file
            await Assertions.Expect(page.Locator("#composer")).ToBeVisibleAsync();
            await ShotAsync("transcribe-ask");
            await page.EvaluateAsync("location.hash = '#/transcribe'");
            await Assertions.Expect(page.Locator(".said")).ToHaveCountAsync(2); // it is still there
            lock (said) Assert.Empty(said);
        }
        catch { await ShotAsync("transcribe-failed"); throw; }
        finally
        {
            await server.DisposeAsync();
            Directory.Delete(folder, recursive: true);
        }
    }
}
