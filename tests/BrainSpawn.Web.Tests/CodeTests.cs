using System.Text.Json;
using Microsoft.Playwright;
using Xunit;
using Xunit.Abstractions;

namespace BrainSpawn.Web.Tests;

/// <summary>Code in an answer can be copied, and JavaScript runs in a worker of its own. What a model has run goes the same way.</summary>
public sealed class CodeTests(Site site, ITestOutputHelper output) : IClassFixture<Site>
{
    const string Good = "const prices = [12.5, 7, 30];\nconst total = prices.reduce((a, b) => a + b, 0);\nconsole.log('Total:', total);\nconsole.log(prices.toSorted((a, b) => a - b));";

    /// <summary>A chat that is there already, with this answer.</summary>
    static async Task<AppRig> OpenAsync(Site site, string answer, bool phone = false)
    {
        var app = await AppRig.OpenAsync(site, "", phone ? ColorScheme.Light : ColorScheme.Dark, phone ? 360 : 1280, phone ? 740 : 860, phone);
        await app.Context.GrantPermissionsAsync(["clipboard-read", "clipboard-write"]);
        var chat = JsonSerializer.Serialize(new { id = new string('c', 32), title = "Code", updated = "2026-12-20T10:00:00Z", messages = new[] { new { role = "user", text = "Show me" }, new { role = "assistant", text = answer } } });
        await app.Page.EvaluateAsync("""
            async chat => {
                const folder = await (await navigator.storage.getDirectory()).getDirectoryHandle('chats', { create: true });
                const file = await (await folder.getFileHandle('c'.repeat(32) + '.json', { create: true })).createWritable();
                await file.write(chat);
                await file.close();
            }
            """, chat);
        await app.ReloadAsync();
        if (phone) await app.Page.GetByRole(AriaRole.Button, new() { Name = "Open the menu" }).ClickAsync();
        await app.Page.Locator(".chats a").ClickAsync();
        await Assertions.Expect(app.Page.Locator(".message.assistant > .prose")).ToBeVisibleAsync();
        return app;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Code_in_an_answer_is_copied_and_javascript_runs(bool phone)
    {
        await using var app = await OpenAsync(site, $"Here it is:\n\n```javascript\n{Good}\n```\n\nThe same in **Python**:\n\n```python\nprint(sum([12.5, 7, 30]))\n```\n\n- In a list:\n\n  ```js\n  1 + 1\n  ```\n\nDone.", phone);
        var page = app.Page;
        var pieces = page.Locator(".message.assistant .code-piece");
        await Assertions.Expect(pieces).ToHaveCountAsync(2); // the one in the list stays as it was
        await Assertions.Expect(page.Locator(".message.assistant .prose pre")).ToHaveCountAsync(3);
        await Assertions.Expect(page.Locator(".message.assistant .prose strong")).ToHaveTextAsync("Python");
        await Assertions.Expect(pieces.Nth(1).Locator(".run-code")).ToHaveCountAsync(0); // only JavaScript can be run
        await Assertions.Expect(pieces.Nth(0).Locator("pre code")).ToHaveTextAsync(Good);
        await pieces.Nth(0).Locator(".copy-code").ClickAsync();
        Assert.Equal(Good, (await page.EvaluateAsync<string>("navigator.clipboard.readText()")).ReplaceLineEndings("\n").TrimEnd());
        var clock = System.Diagnostics.Stopwatch.StartNew();
        await pieces.Nth(0).Locator(".run-code").ClickAsync();
        await Assertions.Expect(pieces.Nth(0).Locator(".code-output")).ToHaveTextAsync("Total: 49.5\n[7,12.5,30]", new() { Timeout = 90_000 });
        output.WriteLine($"ran in {clock.ElapsedMilliseconds} ms, with the start of its worker");
        await app.ShotAsync("code-ran" + (phone ? "-phone" : ""));
        Assert.True(await page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= innerWidth"), "The page is wider than the window");
        app.AssertClean();
    }

    /// <summary>A long one too: 50,000 rows go into the worker and are read there.</summary>
    [Fact]
    public async Task Code_finds_the_tables_of_the_chat()
    {
        const string asks = "console.log(typeof tables === 'undefined' ? 'none' : Object.values(tables).map(t => t.length + ' ' + t.reduce((sum, r) => sum + r.Amount, 0)).join(', '))";
        await using var app = await OpenAsync(site, $"```js\n{asks}\n```");
        var (page, output1) = (app.Page, app.Page.Locator(".code-output"));
        await page.Locator(".run-code").ClickAsync();
        await Assertions.Expect(output1).ToHaveTextAsync("none", new() { Timeout = 90_000 });
        await AddAsync("small.csv", "Region,Amount\nNorth,1.5\nSouth,2\n");
        await page.Locator(".run-code").ClickAsync();
        await Assertions.Expect(output1).ToHaveTextAsync("2 3.5", new() { Timeout = 90_000 });
        await AddAsync("long.csv", "Id,Name,Amount\n" + string.Concat(Enumerable.Range(1, 50_000).Select(i => $"{i},Customer {i},{i % 100}.25\n")));
        var clock = System.Diagnostics.Stopwatch.StartNew();
        await page.Locator(".run-code").ClickAsync();
        await Assertions.Expect(output1).ToHaveTextAsync("2 3.5, 50000 2487500", new() { Timeout = 120_000 });
        output.WriteLine($"50,000 rows: {clock.ElapsedMilliseconds} ms");
        app.AssertClean();

        async Task AddAsync(string name, string text)
        {
            var files = page.Locator("#files .file:not(#reading-file)");
            var had = await files.CountAsync();
            await page.Locator("#add-files").SetInputFilesAsync(new FilePayload { Name = name, MimeType = "text/csv", Buffer = System.Text.Encoding.UTF8.GetBytes(text) });
            await Assertions.Expect(files).ToHaveCountAsync(had + 1, new() { Timeout = 90_000 });
        }
    }

    /// <summary>Whatever the program does, the page stays as it is, and the next program runs.</summary>
    [Fact]
    public async Task A_program_without_end_or_bounds_harms_nothing()
    {
        string[] bad = ["while (true) {}", "function f() { return f() + 1 } f()", "const o = { toString() { return '' + this } }; '' + o", "let b = 3n; while (true) b = b * b", "const a = []; while (true) a.push(new Array(1000).fill(1))"];
        await using var app = await OpenAsync(site, string.Join("\n\n", bad.Append(Good).Select(code => $"```js\n{code}\n```")));
        var (page, pieces) = (app.Page, app.Page.Locator(".code-piece"));
        // Stopped by the user
        await pieces.Nth(0).Locator(".run-code").ClickAsync();
        await Assertions.Expect(pieces.Nth(0).GetByRole(AriaRole.Status)).ToHaveTextAsync("Running");
        await Task.Delay(1500);
        await pieces.Nth(0).GetByRole(AriaRole.Button, new() { Name = "Stop it" }).ClickAsync();
        await Assertions.Expect(pieces.Nth(0).Locator(".run-code")).ToHaveAttributeAsync("title", "Run");
        await Assertions.Expect(pieces.Nth(0).Locator(".code-output")).ToHaveCountAsync(0);
        // By itself, all at once
        for (var i = 0; i < bad.Length; i++) await pieces.Nth(i).Locator(".run-code").ClickAsync();
        for (var i = 0; i < bad.Length; i++)
        {
            await Assertions.Expect(pieces.Nth(i).Locator(".code-output")).ToBeVisibleAsync(new() { Timeout = 120_000 });
            output.WriteLine($"{bad[i]} -> {await pieces.Nth(i).Locator(".code-output").InnerTextAsync()}");
            await Assertions.Expect(pieces.Nth(i).Locator(".code-output")).ToHaveAttributeAsync("role", "alert");
        }
        await pieces.Nth(bad.Length).Locator(".run-code").ClickAsync();
        await Assertions.Expect(pieces.Nth(bad.Length).Locator(".code-output")).ToContainTextAsync("Total: 49.5", new() { Timeout = 90_000 });
        await app.ShotAsync("code-stopped");
    }
}
