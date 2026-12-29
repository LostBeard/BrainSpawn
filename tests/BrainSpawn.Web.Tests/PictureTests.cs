using Microsoft.Playwright;

namespace BrainSpawn.Web.Tests;

/// <summary>Pictures in a chat, as far as the page alone does it. What a model sees in them: SeeingTests, and the last one here with a real chip.</summary>
public class PictureTests(Site site, Xunit.Abstractions.ITestOutputHelper output) : IClassFixture<Site>
{
    static Task ToyAsync(IPage page) => page.Locator("#model").SelectOptionAsync("tinystories:260k");

    static ILocator Attached(IPage page) => page.Locator("#attached img");

    static Task<string> SizesAsync(IPage page) => page.EvaluateAsync<string>("async () => { const all = [...document.querySelectorAll('#attached img')]; await Promise.all(all.map(i => i.decode())); return all.map(i => i.naturalWidth + 'x' + i.naturalHeight).join(' '); }");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_picture_waits_for_a_model_that_can_see(bool phone)
    {
        await using var app = await AppRig.OpenAsync(site, "", phone ? ColorScheme.Light : ColorScheme.Dark, phone ? 360 : 1280, phone ? 740 : 860, phone);
        var page = app.Page;
        await ToyAsync(page);
        await page.Locator("#add-files").SetInputFilesAsync([await DrawnPicture.OfAsync(page, "red"), await DrawnPicture.OfAsync(page, "blue", "image/jpeg"), await DrawnPicture.OfAsync(page, "green", "image/webp")]);
        await Assertions.Expect(Attached(page)).ToHaveCountAsync(3);
        Assert.Equal("640x480 640x480 640x480", await SizesAsync(page));
        await page.Locator("#composer").FillAsync("What is this?");
        await Assertions.Expect(page.Locator("#cannot-see strong")).ToHaveTextAsync("Story toy can't see pictures");
        await Assertions.Expect(page.Locator("#cannot-see a")).ToHaveAttributeAsync("href", "#/models");
        await Assertions.Expect(page.Locator("#send")).ToBeDisabledAsync();
        await page.Locator("#composer").PressAsync("Enter");
        await Assertions.Expect(page.Locator(".message")).ToHaveCountAsync(0);
        Assert.False(await page.EvaluateAsync<bool>("document.documentElement.scrollWidth > innerWidth"));
        await app.ShotAsync("pictures-blind" + (phone ? "-phone" : ""));

        // The same one again is still one.
        await page.Locator("#add-files").SetInputFilesAsync(await DrawnPicture.OfAsync(page, "red"));
        await Assertions.Expect(page.Locator("#reading-file")).ToHaveCountAsync(0);
        await Assertions.Expect(Attached(page)).ToHaveCountAsync(3);

        foreach (var left in new[] { 2, 1, 0 })
        {
            await page.Locator("#attached button").First.ClickAsync();
            await Assertions.Expect(Attached(page)).ToHaveCountAsync(left);
        }
        await Assertions.Expect(page.Locator("#cannot-see")).ToHaveCountAsync(0);
        await Assertions.Expect(page.Locator("#send")).ToBeEnabledAsync();

        // One click for a model that can. It is downloaded after a question, as always.
        await app.GiveRoomAsync(4_000_000_000);
        await page.Locator("#add-files").SetInputFilesAsync(await DrawnPicture.OfAsync(page, "red"));
        await page.Locator("#cannot-see [data-use]").ClickAsync();
        await Assertions.Expect(page.Locator("#cannot-see")).ToHaveCountAsync(0);
        await page.Locator("#send").ClickAsync();
        await Assertions.Expect(page.Locator("#consent-title")).ToContainTextAsync("738 MB");
        await app.ShotAsync("pictures-get" + (phone ? "-phone" : ""));
        app.AssertClean();
    }

    [Fact]
    public async Task Pictures_can_be_dropped_and_pasted_and_text_is_left_alone()
    {
        await using var app = await AppRig.OpenAsync(site, "", ColorScheme.Dark, 1280, 860, false);
        var page = app.Page;
        await ToyAsync(page);
        // Whether the page kept the event from the browser.
        const string Send = """
            async ([kind, color, text]) => {
                const canvas = new OffscreenCanvas(300, 200), paint = canvas.getContext('2d');
                paint.fillStyle = color; paint.fillRect(0, 0, 300, 200);
                const data = new DataTransfer();
                if (color) data.items.add(new File([await canvas.convertToBlob()], color + '.png', { type: 'image/png' }));
                if (text) data.setData('text/plain', text);
                const event = kind === 'drop' ? new DragEvent('drop', { dataTransfer: data, bubbles: true, cancelable: true }) : new ClipboardEvent('paste', { clipboardData: data, bubbles: true, cancelable: true });
                return !document.querySelector('#composer').dispatchEvent(event);
            }
            """;
        Assert.True(await page.EvaluateAsync<bool>(Send, new[] { "drop", "red", "" }));
        await Assertions.Expect(Attached(page)).ToHaveCountAsync(1);
        await Assertions.Expect(page.Locator("#reading-file")).ToHaveCountAsync(0);
        Assert.True(await page.EvaluateAsync<bool>(Send, new[] { "paste", "blue", "" }));
        await Assertions.Expect(Attached(page)).ToHaveCountAsync(2);
        await Assertions.Expect(page.Locator("#reading-file")).ToHaveCountAsync(0);
        Assert.False(await page.EvaluateAsync<bool>(Send, new[] { "paste", "", "only text" }));
        Assert.False(await page.EvaluateAsync<bool>(Send, new[] { "paste", "green", "copied from an office program" }));
        await Task.Delay(500); // time for a third to appear, if one did
        await Assertions.Expect(Attached(page)).ToHaveCountAsync(2);
        app.AssertClean();
    }

    /// <summary>A phone saves a picture lying down and notes which way is up. The model must get it upright, as the user sees it, and a damaged one is refused by name.</summary>
    [Fact]
    public async Task A_photo_is_kept_upright_and_a_damaged_one_is_refused()
    {
        await using var app = await AppRig.OpenAsync(site, "", ColorScheme.Dark, 1280, 860, false);
        var page = app.Page;
        await ToyAsync(page);
        var plain = await DrawnPicture.OfAsync(page, "red", "image/jpeg");
        byte[] turned = [0xFF, 0xE1, 0, 34, .. "Exif\0\0"u8, .. "MM"u8, 0, 42, 0, 0, 0, 8, 0, 1, 0x01, 0x12, 0, 3, 0, 0, 0, 1, 0, 6, 0, 0, 0, 0, 0, 0]; // orientation 6: a quarter turn
        Assert.Equal(36, turned.Length);
        await page.Locator("#add-files").SetInputFilesAsync(new FilePayload[] {
            new() { Name = "IMG_1.jpg", MimeType = "image/jpeg", Buffer = [.. plain.Buffer[..2], .. turned, .. plain.Buffer[2..]] },
            new() { Name = "broken.png", MimeType = "image/png", Buffer = [1, 2, 3, 4] } });
        await Assertions.Expect(page.Locator(".unread")).ToContainTextAsync("broken.png couldn't be added. This browser can't open that picture.");
        await Assertions.Expect(Attached(page)).ToHaveCountAsync(1);
        Assert.Equal("480x640", await SizesAsync(page));
        Assert.False(await page.EvaluateAsync<bool>("""
            async () => {
                const bytes = new Uint8Array(await (await fetch(document.querySelector('#attached img').src)).arrayBuffer());
                return new TextDecoder('latin1').decode(bytes).includes('Exif');
            }
            """)); // turned for good, so that nobody has to know about the note
        app.AssertClean();
    }

    /// <summary>A real model that sees, in the browser on this machine's own chip.</summary>
    [RealChipFact]
    public async Task A_model_sees_pictures_in_the_browser()
    {
        await using var app = await AppRig.OpenOnDiskAsync(site);
        var (page, clock) = (app.Page, System.Diagnostics.Stopwatch.StartNew());
        await page.Locator("#model").SelectOptionAsync("hf.co/unsloth/Qwen3.5-0.8B-GGUF:Q4_K_M");
        if (await page.Locator("#think").GetAttributeAsync("aria-pressed") == "true") await page.Locator("#think").ClickAsync();
        foreach (var (color, type, count) in new[] { ("red", "image/png", 1), ("blue", "image/jpeg", 2), ("green", "image/webp", 3) })
        {
            await page.Locator("#add-files").SetInputFilesAsync(await DrawnPicture.OfAsync(page, color, type));
            await Assertions.Expect(Attached(page)).ToHaveCountAsync(1);
            await page.Locator("#composer").FillAsync("What color is the circle in this picture? Answer with one word.");
            clock.Restart();
            await page.Locator("#composer").PressAsync("Enter");
            if (count == 1)
            {
                await page.Locator("#agree").Or(page.Locator("#activity")).First.WaitForAsync();
                if (await page.Locator("#agree").IsVisibleAsync()) { await app.ShotAsync("pictures-consent"); await page.Locator("#agree").ClickAsync(); }
            }
            await VoiceTests.UntilAsync(app, $"document.querySelectorAll('.message.assistant:not(.writing) .under').length === {count} || document.querySelector('#chat-error') !== null", 900);
            if (await page.Locator("#chat-error").CountAsync() > 0) Assert.Fail(await page.Locator("#chat-error").InnerTextAsync() + "\n" + app.Story);
            var answer = await page.Locator(".message.assistant .prose").Last.InnerTextAsync();
            output.WriteLine($"{color}: {answer}, {clock.Elapsed.TotalSeconds:0.0} s");
            Assert.Contains(color, answer, StringComparison.OrdinalIgnoreCase);
        }
        await app.ShotAsync("pictures-seen");
        app.AssertClean();
    }
}
