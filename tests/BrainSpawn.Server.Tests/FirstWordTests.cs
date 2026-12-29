using Microsoft.Playwright;
using Xunit.Abstractions;

namespace BrainSpawn.Server.Tests;

/// <summary>An answer that comes in pieces: until there is a word to read, the page says what goes on.</summary>
public class FirstWordTests(ITestOutputHelper output)
{
    /// <summary>Stands between the page and the server, and hands on each piece when the test says so.</summary>
    const string Slowly = """
        () => {
            const real = window.fetch, line = content => new TextEncoder().encode(JSON.stringify({ model: 'toy', message: { role: 'assistant', content }, done: false }) + '\n');
            window.fetch = async (what, how) => {
                if (!String(what.url ?? what).endsWith('/api/chat')) return real(what, how);
                window.asked = true;
                return new Response(new ReadableStream({ start(to) {
                    window.say = content => to.enqueue(line(content));
                    window.finish = () => { to.enqueue(new TextEncoder().encode(JSON.stringify({ model: 'toy', message: { role: 'assistant', content: '' }, done: true, done_reason: 'stop' }) + '\n')); to.close(); };
                } }), { headers: { 'Content-Type': 'application/x-ndjson' } });
            };
        }
        """;

    [WindowFact]
    public async Task A_mark_without_a_word_is_no_answer_yet()
    {
        await using var app = await ToyWindow.OpenAsync(output, "", 1280, 860);
        var page = app.Page;
        await page.Locator("#model").SelectOptionAsync("tinystories:260k", new() { Timeout = 60_000 });
        await page.EvaluateAsync(Slowly);
        foreach (var mark in new[] { "## ", "**", "\n\n", "```csharp\n" })
        {
            output.WriteLine(mark.Trim());
            await page.GetByRole(AriaRole.Link, new() { Name = "New chat" }).ClickAsync();
            await page.EvaluateAsync("() => { window.say = null; }");
            await page.Locator("#composer").FillAsync("Tell me about a dog");
            await page.Keyboard.PressAsync("Enter");
            await page.WaitForFunctionAsync("() => window.say", null, new() { Timeout = 60_000 });

            await page.EvaluateAsync("text => window.say(text)", mark);
            await Assertions.Expect(page.Locator("#activity")).ToHaveTextAsync("Writing");
            await Task.Delay(1000); // longer than the page waits between two looks at the engine
            await Assertions.Expect(page.Locator("#activity")).ToHaveTextAsync("Writing");
            await Assertions.Expect(page.Locator(".message.writing")).ToHaveCountAsync(0);

            await page.EvaluateAsync("text => window.say(text)", "Kind");
            await Assertions.Expect(page.Locator(".message.writing .prose")).ToContainTextAsync("Kind");
            await Assertions.Expect(page.Locator("#activity")).ToHaveCountAsync(0);
            await page.EvaluateAsync("() => window.finish()");
            await Assertions.Expect(page.Locator(".message.assistant:not(.writing) .prose")).ToContainTextAsync("Kind");
        }
    }
}
