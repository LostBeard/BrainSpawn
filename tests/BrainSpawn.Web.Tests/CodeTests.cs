using System.Text.Json;
using Microsoft.Playwright;
using Xunit;
using Xunit.Abstractions;

namespace BrainSpawn.Web.Tests;

/// <summary>Code in an answer can be copied, and JavaScript and Python run in a worker of its own. What a model has run goes the same way.</summary>
public sealed class CodeTests(Site site, ITestOutputHelper output) : IClassFixture<Site>
{
    const string Good = "const prices = [12.5, 7, 30];\nconst total = prices.reduce((a, b) => a + b, 0);\nconsole.log('Total:', total);\nconsole.log(prices.toSorted((a, b) => a - b));";

    /// <summary>A chat that is there already, with this answer.</summary>
    static async Task<AppRig> OpenAsync(Site site, string answer, bool phone = false, object[]? steps = null)
    {
        var app = await AppRig.OpenAsync(site, "", phone ? ColorScheme.Light : ColorScheme.Dark, phone ? 360 : 1280, phone ? 740 : 860, phone);
        await app.Context.GrantPermissionsAsync(["clipboard-read", "clipboard-write"]);
        var chat = JsonSerializer.Serialize(new { id = new string('c', 32), title = "Code", updated = "2026-12-20T10:00:00Z", messages = new[] { new { role = "user", text = "Show me", steps = (object[]?)null }, new { role = "assistant", text = answer, steps } } });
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
    public async Task Code_in_an_answer_is_copied_and_runs(bool phone)
    {
        await using var app = await OpenAsync(site, $"Here it is:\n\n```javascript\n{Good}\n```\n\nThe same in **Python**:\n\n```python\nprint(sum([12.5, 7, 30]))\n```\n\n- In a list:\n\n  ```js\n  1 + 1\n  ```\n\nDone.", phone);
        var page = app.Page;
        var pieces = page.Locator(".message.assistant .code-piece");
        await Assertions.Expect(pieces).ToHaveCountAsync(2); // the one in the list stays as it was
        await Assertions.Expect(page.Locator(".message.assistant .prose pre")).ToHaveCountAsync(3);
        await Assertions.Expect(page.Locator(".message.assistant .prose strong")).ToHaveTextAsync("Python");
        await Assertions.Expect(pieces.Nth(0).Locator("pre code")).ToHaveTextAsync(Good);
        await pieces.Nth(0).Locator(".copy-code").ClickAsync();
        Assert.Equal(Good, (await page.EvaluateAsync<string>("navigator.clipboard.readText()")).ReplaceLineEndings("\n").TrimEnd());
        var clock = System.Diagnostics.Stopwatch.StartNew();
        await pieces.Nth(0).Locator(".run-code").ClickAsync();
        await Assertions.Expect(pieces.Nth(0).Locator(".code-output")).ToHaveTextAsync("Total: 49.5\n[7,12.5,30]", new() { Timeout = 90_000 });
        output.WriteLine($"ran in {clock.ElapsedMilliseconds} ms, with the start of its worker");
        foreach (var time in (string[])["first", "second"])
        {
            clock.Restart();
            await pieces.Nth(1).Locator(".run-code").ClickAsync();
            await Assertions.Expect(pieces.Nth(1).Locator(".code-output")).ToHaveTextAsync("49.5", new() { Timeout = 180_000 });
            output.WriteLine($"Python, {time} time: {clock.ElapsedMilliseconds} ms, with the start of its worker");
            await Assertions.Expect(pieces.Nth(1).Locator(".code-output")).ToHaveAttributeAsync("role", "status");
        }
        await app.ShotAsync("code-ran" + (phone ? "-phone" : ""));
        Assert.True(await page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= innerWidth"), "The page is wider than the window");
        app.AssertClean();
    }

    /// <summary>A chart is shown under the program in the colours of the theme, and every file can be saved.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Charts_and_files_of_a_program_are_shown(bool phone)
    {
        const string Code = "import matplotlib.pyplot as plt\nmonths = ['Jan', 'Feb', 'Mar', 'Apr', 'May', 'Jun']\nfor name, sold in {'Laptops': [30, 42, 38, 51, 60, 72], 'Phones': [55, 50, 52, 47, 49, 44]}.items():\n    plt.plot(months, sold, marker='o', label=name)\nplt.title('Units sold')\nplt.legend()\nplt.show()\nwith open('units.csv', 'w') as f: f.write('Month,Laptops\\nJan,30\\n')\nprint('Laptops have overtaken phones.')";
        await using var app = await OpenAsync(site, $"```python\n{Code}\n```", phone);
        var (page, piece) = (app.Page, app.Page.Locator(".message.assistant .code-piece"));
        await piece.Locator(".run-code").ClickAsync();
        await Assertions.Expect(piece.Locator(".code-output")).ToHaveTextAsync("Laptops have overtaken phones.", new() { Timeout = 180_000 });
        var picture = piece.Locator(".made-file img");
        await Assertions.Expect(picture).ToHaveAttributeAsync("alt", "Units sold");
        Assert.Equal(phone ? 360 : 680, await picture.EvaluateAsync<int>("async i => { await i.decode(); return i.naturalWidth; }"));
        await Assertions.Expect(piece.Locator(".made-file figcaption span")).ToHaveTextAsync(["chart-1.svg", "units.csv"]);
        await picture.ScrollIntoViewIfNeededAsync();
        await app.ShotAsync("code-chart" + (phone ? "-phone" : ""));
        var saved = await page.RunAndWaitForDownloadAsync(() => piece.GetByLabel("Save units.csv as a file").ClickAsync());
        Assert.Equal("units.csv", saved.SuggestedFilename);
        Assert.Equal("Month,Laptops\nJan,30\n", await File.ReadAllTextAsync(await saved.PathAsync()));
        Assert.True(await page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= innerWidth"), "The page is wider than the window");
        app.AssertClean();
    }

    /// <summary>What a model has drawn with a program stands in its answer, and is still there when the chat is opened again. The program itself is folded away.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_chart_stays_with_its_answer(bool phone)
    {
        const string Wide = "<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 680 300' width='680' height='300'><title>Sales &amp; more</title><style>:root{--paper:#ffffff;--bar:#257de0}@media (prefers-color-scheme:dark){:root{--paper:#191919;--bar:#338ced}}</style><rect width='680' height='300' fill='var(--paper)'/><rect x='60' y='80' width='24' height='200' fill='var(--bar)'/></svg>";
        object[] steps = [new { tool = "run_code", title = "Run code", arguments = """{"code":"plt.bar(['a'], [1])\nplt.show()"}""", result = "(The user now sees: sales/chart-1.svg)", failed = false, files = new[] { new { name = "sales/chart-1.svg", text = Wide, coded = false, narrow = (string?)Wide.Replace("680", "360") }, new { name = "raw.bin", text = "AAH/", coded = true, narrow = (string?)null } } }];
        await using var app = await OpenAsync(site, "Here are your sales.", phone, steps);
        var (page, answer) = (app.Page, app.Page.Locator(".message.assistant"));
        var picture = answer.Locator(".made-file img");
        await Assertions.Expect(picture).ToHaveAttributeAsync("alt", "Sales & more");
        await Assertions.Expect(picture).ToBeVisibleAsync();
        Assert.Equal(phone ? 360 : 680, await picture.EvaluateAsync<int>("async i => { await i.decode(); return i.naturalWidth; }"));
        await Assertions.Expect(answer.Locator(".made-file figcaption span")).ToHaveTextAsync(["chart-1.svg", "raw.bin"]);
        await Assertions.Expect(answer.Locator(".step pre").First).ToHaveTextAsync("plt.bar(['a'], [1])\nplt.show()"); // without "code:" before it
        await Assertions.Expect(answer.Locator(".step pre").First).ToBeHiddenAsync();
        await Assertions.Expect(answer.Locator(".step summary")).ToHaveTextAsync("Used Run code: made chart-1.svg, raw.bin");
        var saved = await page.RunAndWaitForDownloadAsync(() => answer.GetByLabel("Save raw.bin as a file").ClickAsync());
        Assert.Equal([0, 1, 255], await File.ReadAllBytesAsync(await saved.PathAsync()));
        await app.ShotAsync("chart-in-answer" + (phone ? "-phone" : ""));
        Assert.True(await page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= innerWidth"), "The page is wider than the window");
        app.AssertClean();
    }

    /// <summary>Python has nothing but what is given to it, in the browser as on the desktop (PythonTests): each call of its world goes through the page's own code.</summary>
    [Fact]
    public async Task Python_runs_in_the_browser_as_on_the_desktop()
    {
        (string Code, string Says, bool Fails)[] programs =
        [
            ("import json, statistics, datetime, collections, random, hashlib, re\nprint(statistics.median([3, 1, 2]), (datetime.date(2026, 10, 17) - datetime.date(2024, 3, 3)).days)", "2 958", false),
            ("import time\nt = time.time()\ntime.sleep(3600)\nprint(round((time.time() - t) / 60))", "60", false),
            ("import os\nos.makedirs('a/b')\nwith open('a/b/c.txt', 'w') as f: f.write('Grüße 🐍')\nos.rename('a/b/c.txt', 'a/d.txt')\nprint(os.listdir('a'), open('a/d.txt').read(), os.path.getsize('a/d.txt'))", "['b', 'd.txt'] Grüße 🐍 12", false),
            ("data = {'x': 1}\nprint('before')\nprint(data['y'])", "before\nError in line 3: KeyError: 'y' It is here: print(data['y'])", true),
            ("x = []\nwhile True: x.append('a' * 10**7)", "Error in line 2: MemoryError It is here: while True: x.append('a' * 10**7)", true),
            ("def f(n): return f(n + 1)\nf(0)", "Error in line 1: RecursionError: maximum recursion depth exceeded It is here: def f(n): return f(n + 1)", true),
            ("while True: pass", "The program was stopped: it did not end within 10 seconds.", true),
            ("import os\nprint(sorted(os.listdir('/')), dict(os.environ))", "['lib', 'program.py'] {}", false),
        ];
        await using var app = await OpenAsync(site, string.Join("\n\n", programs.Select(p => $"```python\n{p.Code}\n```")));
        var pieces = app.Page.Locator(".message.assistant .code-piece");
        for (var i = 0; i < programs.Length; i++)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            await pieces.Nth(i).Locator(".run-code").ClickAsync();
            var said = pieces.Nth(i).Locator(".code-output");
            await Assertions.Expect(said).ToBeVisibleAsync(new() { Timeout = 180_000 });
            output.WriteLine($"{clock.ElapsedMilliseconds} ms: {await said.InnerTextAsync()}");
            await Assertions.Expect(said).ToHaveTextAsync(programs[i].Says);
            await Assertions.Expect(said).ToHaveAttributeAsync("role", programs[i].Fails ? "alert" : "status");
        }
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
