using Microsoft.Playwright;
using Xunit.Abstractions;

namespace BrainSpawn.Server.Tests;

/// <summary>TJ saw a chat that did not scroll along (2026-12-27), in a window that was as small as this one. Nothing here scrolls but the page itself.</summary>
public sealed class FollowTests(ITestOutputHelper output)
{
    [WindowFact]
    public async Task A_chat_in_a_small_window_scrolls_along_with_its_answers()
    {
        await using var app = await ToyWindow.OpenAsync(output, "models", 1010, 650);
        var page = app.Page;
        await page.Locator("#models [data-model='tinystories:260k']").GetByRole(AriaRole.Button, new() { Name = "Use", Exact = true }).ClickAsync(new() { Timeout = 60_000 });
        await page.EvaluateAsync("location.hash = '#/'");
        await page.Locator("#composer").WaitForAsync();
        // Looks at every change of the page, and notes how far below the sight the chat ended two frames later.
        await page.EvaluateAsync("""
            () => {
                window.below = [];
                const look = () => requestAnimationFrame(() => requestAnimationFrame(() => {
                    const last = [...document.querySelectorAll('.message')].at(-1), box = last?.closest('main, .chat, [class*=scroll]') ?? document.querySelector('main');
                    let e = last; while (e && !(e.scrollHeight > e.clientHeight + 1 && /auto|scroll/.test(getComputedStyle(e).overflowY))) e = e.parentElement;
                    if (e) window.below.push(Math.round(e.scrollHeight - e.scrollTop - e.clientHeight));
                }));
                new MutationObserver(look).observe(document.querySelector('main'), { childList: true, subtree: true, characterData: true });
            }
            """);
        for (var i = 1; i <= 10; i++)
        {
            await page.Locator("#composer").FillAsync($"Tell me a long story about dog number {i}");
            await page.Keyboard.PressAsync("Enter");
            await Assertions.Expect(page.Locator(".message.assistant:not(.writing)")).ToHaveCountAsync(i, new() { Timeout = 200_000 });
            await Assertions.Expect(page.Locator("#send")).ToHaveCountAsync(1, new() { Timeout = 20_000 });
        }
        await page.WaitForTimeoutAsync(300);
        await app.ShotAsync("follow-small");
        var below = await page.EvaluateAsync<int[]>("window.below");
        output.WriteLine($"{below.Length} looks, at most {below.DefaultIfEmpty().Max()} px below the sight, {below.LastOrDefault()} at the end");
        Assert.True(below.Length > 20, "The chat was never higher than the window, so nothing was tested.");
        Assert.InRange(below[^1], 0, 2);
        Assert.InRange(below.Max(), 0, 80); // a line or two may come between two looks
        app.AssertClean();
    }
}
