using Microsoft.Playwright;
using Xunit.Abstractions;

namespace BrainSpawn.Server.Tests;

/// <summary>TJ saw a chat that did not scroll along (2026-12-27), in a window that was as small as this one. Nothing here scrolls but the page itself.</summary>
public sealed class FollowTests(ITestOutputHelper output)
{
    /// <summary>The answer that is being written is worked out as a whole each time it is drawn. The longer it is, the longer that takes, so it is drawn less often then: the page has to stay usable, and must not fall behind the model.</summary>
    [WindowFact]
    public async Task A_very_long_answer_does_not_take_the_page_away_from_the_user()
    {
        await using var window = await ToyWindow.OpenAsync(output, "models");
        var page = window.Page;
        await page.Locator("#models [data-model='tinystories:260k']").GetByRole(AriaRole.Button, new() { Name = "Use", Exact = true }).ClickAsync(new() { Timeout = 60_000 });
        await page.EvaluateAsync("location.hash = '#/'");
        await page.Locator("#composer").WaitForAsync();
        const int Pieces = 2400, PerSecond = 200;
        // As from a very quick model: 60,000 characters in 12 seconds.
        await page.EvaluateAsync($$"""
            () => {
                const real = window.fetch, line = o => new TextEncoder().encode(JSON.stringify(o) + '\n');
                window.fetch = (what, how) => {
                    if (!String(what?.url ?? what).includes('/api/chat')) return real(what, how);
                    const began = performance.now(); let sent = 0;
                    const words = i => i % 40 === 0 ? `\n\n## Part ${i / 40}\n\n` : i % 40 === 20 ? '\n\n- a point with **weight**\n- another one\n\n' : 'some more `words` of text ';
                    return Promise.resolve(new Response(new ReadableStream({ async pull(to) {
                        const wait = began + sent * 1000 / {{PerSecond}} - performance.now(); if (wait > 0) await new Promise(r => setTimeout(r, wait));
                        do to.enqueue(line({ message: { role: 'assistant', content: words(sent) }, done: false })); while (++sent < {{Pieces}} && began + sent * 1000 / {{PerSecond}} < performance.now());
                        if (sent < {{Pieces}}) return;
                        window.sentIn = performance.now() - began;
                        to.enqueue(line({ message: { role: 'assistant', content: 'The end.' }, done: true, done_reason: 'stop', eval_count: sent, eval_duration: 1e9, prompt_eval_count: 1, prompt_eval_duration: 1 })); to.close();
                    } }), { headers: { 'Content-Type': 'application/x-ndjson' } }));
                };
                window.tasks = []; new PerformanceObserver(l => l.getEntries().forEach(e => window.tasks.push(e.duration))).observe({ type: 'longtask' });
            }
            """);
        await page.Locator("#composer").FillAsync("Write a book");
        var clock = System.Diagnostics.Stopwatch.StartNew();
        await page.Locator("#composer").PressAsync("Enter");
        await Assertions.Expect(page.Locator("#again")).ToBeVisibleAsync(new() { Timeout = 120_000 });
        var took = clock.Elapsed.TotalSeconds;
        await Assertions.Expect(page.Locator(".message.assistant .prose")).ToContainTextAsync("The end.");
        var (blocked, longest, sent) = (await page.EvaluateAsync<double>("window.tasks.reduce((a, b) => a + b, 0) / 1000"), await page.EvaluateAsync<double>("Math.max(0, ...window.tasks)"), await page.EvaluateAsync<double>("window.sentIn / 1000"));
        output.WriteLine($"sent in {sent:0.0} s, there after {took:0.0} s, page blocked for {blocked:0.0} s, at most {longest:0} ms at a time");
        Assert.InRange(blocked / took, 0, 0.25); // 0.38 and 0.39 when it was drawn 15 times a second to the end, 0.14 now
        window.AssertClean();
    }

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
