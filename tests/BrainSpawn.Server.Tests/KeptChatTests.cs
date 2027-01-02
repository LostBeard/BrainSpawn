using System.Text.RegularExpressions;
using BrainSpawn.Brain;
using Microsoft.Playwright;
using Xunit.Abstractions;

namespace BrainSpawn.Server.Tests;

/// <summary>Two long chats take turns on the chip: what was read of one is kept while the other is there. The app's real page on its real server with a real model. Needs the web app in artifacts/web.</summary>
public sealed class KeptChatTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(2774, 25_700, 540)] // a GeForce 940MX with SmolLM2 360M
    [InlineData(3000, 10_000, 1500)]
    [InlineData(3000, 1_000, 4096)]
    [InlineData(3000, 100_000, 512)]
    [InlineData(20, 1_000, null)]
    [InlineData(3000, 0, null)]
    public void The_slower_a_device_reads_the_shorter_chats_are_kept(int read, double milliseconds, int? tokens)
    {
        if (tokens is not { } expected) Assert.Null(NativeBrain.WorthKeeping(read, milliseconds));
        else Assert.InRange(NativeBrain.WorthKeeping(read, milliseconds)!.Value, expected - 5, expected + 5);
    }

    [Theory]
    [InlineData(0, 8)]
    [InlineData(18, 8)]
    [InlineData(120, 12)]
    [InlineData(900, 16)]
    public void Kept_chats_may_take_more_where_there_is_room(int free, int room) => Assert.Equal(room * 1_000_000_000L, NativeBrain.RoomForChats(free * 1_000_000_000L));

    /// <summary>A computer can be switched off at any time, so what was left from last time goes at the start, too. Not when the user wants to have it.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task What_is_left_from_last_time_goes_at_the_start_and_at_the_end(bool keep)
    {
        var folder = Path.Combine(Path.GetTempPath(), "brainspawn-test-" + Guid.NewGuid().ToString("N"));
        var data = new DataFolder(folder);
        data.Change(s => s.KeepReadChats = keep);
        Assert.Equal(keep, new DataFolder(folder).Settings.KeepReadChats);
        var left = Path.Combine(folder, "read-chats", "kept-chat-" + new string('a', 32));
        Directory.CreateDirectory(Path.GetDirectoryName(left)!);
        void Leave() { foreach (var end in new[] { "", ".ids" }) File.WriteAllText(left + end, "what was read"); }
        Leave();
        var models = new ModelsHost(data, _ => { }, "cpu", () => []);
        for (var i = 0; File.Exists(left) != keep && i < 50; i++) await Task.Delay(100);
        Assert.Equal(keep, File.Exists(left) && File.Exists(left + ".ids"));
        Leave();
        await models.DisposeAsync();
        Assert.Equal(keep, File.Exists(left) && File.Exists(left + ".ids"));
        Directory.Delete(folder, recursive: true);
    }

    [ModelsFact]
    public async Task A_long_chat_is_not_read_again_after_another_one_and_goes_when_it_is_deleted()
    {
        var folder = Path.Combine(Path.GetTempPath(), "brainspawn-test-" + Guid.NewGuid().ToString("N"));
        var (data, log) = (new DataFolder(folder), new List<string>());
        var models = new ModelsHost(data, line => { lock (log) log.Add(line); }, Environment.GetEnvironmentVariable("BRAINSPAWN_DEVICE"), () => []);
        Directory.CreateDirectory(models.Brain.Folder);
        foreach (var file in Directory.GetFiles(ModelsFactAttribute.Folder!, "*smollm2-360m*")) File.Copy(file, Path.Combine(models.Brain.Folder, Path.GetFileName(file)));
        var kept = models.Brain.KeptFolder!;
        string[] Kept() => Directory.Exists(kept) ? Directory.GetFiles(kept, "*", SearchOption.AllDirectories) : [];
        var server = await AppServer.StartAsync(WindowFactAttribute.Web, data, new ServerRig.Desktop(), brain: models.Brain);
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new() { Channel = "chromium" });
        Assertions.SetDefaultExpectTimeout(20_000);
        var page = await (await browser.NewContextAsync(new() { ViewportSize = new() { Width = 1280, Height = 860 } })).NewPageAsync();
        var plan = (await File.ReadAllTextAsync(TextFileTests.Plan)).ReplaceLineEndings("\n");
        string Text(int part) => plan.Substring(part * 12_000, 10_000);

        async Task AskAsync(string question)
        {
            var before = await page.Locator(".message.assistant:not(.writing) .under").CountAsync();
            await page.Locator("#composer").FillAsync(question);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            await page.Locator("#composer").PressAsync("Enter");
            await Assertions.Expect(page.Locator(".message.assistant:not(.writing) .under")).ToHaveCountAsync(before + 1, new() { Timeout = 300_000 });
            output.WriteLine($"{clock.Elapsed.TotalSeconds:0.0} s, kept: {string.Join(", ", Kept().Select(f => $"{Path.GetFileName(f)} {new FileInfo(f).Length / 1e6:0.0} MB"))}");
        }
        async Task NewAsync(bool temporary = false)
        {
            await page.EvaluateAsync("location.hash = '#/'");
            await page.GetByRole(AriaRole.Link, new() { Name = "New chat" }).First.ClickAsync();
            if (temporary) await page.Locator("#temporary").ClickAsync();
            await page.Locator("#model").SelectOptionAsync(new SelectOptionValue { Label = "SmolLM2 360M" }, new() { Timeout = 60_000 });
        }
        try
        {
            await page.GotoAsync(server.WindowAddress);
            await page.Locator(".shell").WaitForAsync(new() { Timeout = 60_000 });
            await NewAsync();
            await AskAsync(Text(0) + "\n\nAnswer with one word: is this a plan?");
            Assert.Empty(Kept()); // it is on the chip
            await NewAsync();
            await AskAsync(Text(1) + "\n\nAnswer with one word: is this a recipe?");
            Assert.NotEmpty(Kept());
            await page.Locator(".chats a").Last.ClickAsync(); // the first one again
            await Assertions.Expect(page.Locator(".message.user")).ToHaveCountAsync(1);
            await AskAsync("Say hello.");
            var back = models.Brain.Activity.Requests.Where(r => r.Route.Contains("chat") && r.Written > 0).MaxBy(r => r.At)!;
            foreach (var r in models.Brain.Activity.Requests.OrderBy(r => r.At)) output.WriteLine($"{r.Route}: read {r.Read}, had {r.Kept}, wrote {r.Written}, first after {r.First:0.00} s, {r.Seconds:0.0} s, {r.State}");
            Assert.True(back.Kept > 1500 && back.Read < 300, $"It read {back.Read} tokens again and had {back.Kept}.");

            // Deleted: nothing of either is left, neither on the disk nor written later from the chip.
            for (var left = 2; left > 0; left--)
            {
                await page.Locator(".chats a").First.HoverAsync();
                await page.GetByRole(AriaRole.Button, new() { NameRegex = new Regex("^Delete the chat") }).First.ClickAsync();
                await Assertions.Expect(page.Locator(".chats a")).ToHaveCountAsync(left - 1);
            }
            for (var i = 0; Kept().Length > 0; i++) { Assert.True(i < 50, "A deleted chat is still on the disk."); await Task.Delay(100); }

            // A temporary one is never written, whatever comes after it.
            await NewAsync(temporary: true);
            await AskAsync(Text(2) + "\n\nAnswer with one word: is this a song?");
            await NewAsync(temporary: true);
            await AskAsync(Text(1) + "\n\nAnswer with one word: is this a recipe?");
            Assert.Empty(Kept());
        }
        catch { lock (log) output.WriteLine(string.Join('\n', log.TakeLast(30))); throw; }
        finally
        {
            await server.DisposeAsync();
            await models.DisposeAsync();
            output.WriteLine($"After the end: {Kept().Length} files");
            Directory.Delete(folder, recursive: true);
        }
        Assert.Empty(Kept());
    }
}
