using System.Diagnostics;
using BrainSpawn.Brain;
using Xunit;
using Xunit.Abstractions;

namespace BrainSpawn.Server.Tests;

/// <summary>Programs that a model writes. The hostile ones are in <see cref="CodeProcessTests"/>: they would take this process with them.</summary>
public sealed class CodeToolTests
{
    [Theory]
    [InlineData("let s = 0; for (let i = 1; i <= 1000; i++) s += i; console.log(s);", "500500")]
    [InlineData("[3, 1, 2].toSorted().map(n => n ** 2)", "[1,4,9]")]                                              // what it comes to, without printing
    [InlineData("console.log('Total:', 12.5 * 4, { a: 1 }, [1, 'x'], null, undefined, true)", "Total: 50 {\"a\":1} [1,\"x\"] null undefined true")]
    [InlineData("console.log('a'); 7", "a\n(result) 7")]
    [InlineData("const days = (new Date(Date.UTC(2024, 11, 25)) - new Date(Date.UTC(2024, 1, 28))) / 864e5; console.log(days)", "301")] // over a leap day
    [InlineData("const days = Math.floor((new Date('October 17, 2026') - new Date('March 3, 2024')) / (1000 * 60 * 60 * 24)); console.log(days)", "958")] // as models write it, with a change of the clock in between
    [InlineData("new Date('July 20, 1969').toLocaleDateString('en-US', { weekday: 'long' })", "Sunday")]
    [InlineData("console.log(new Map([['a', 1]]), new Set([1, 2, 2]))", "[[\"a\",1]] [1,2]")]
    [InlineData("const wait = async () => 7; console.log(await wait());", "7")]                                     // only allowed in a module or a function
    [InlineData("const x = 5;\nreturn x * 2;", "10")]
    [InlineData("```javascript\nconsole.log('fenced')\n```", "fenced")]
    [InlineData("print('Grüße, 世界 🎉')", "Grüße, 世界 🎉")]
    [InlineData("const a = []; a.push(a); console.log(a.length)", "1")]
    public void It_says_what_the_program_printed(string code, string printed)
    {
        var result = CodeTool.Run(code);
        Assert.Equal((printed, false), (result.Text, result.Failed));
    }

    [Theory]
    [InlineData("console.log('before');\nnull.foo", "before\nError in line 2: Cannot read properties of null")]
    [InlineData("let = ;", "Error in line 1: ")]
    [InlineData("const x = await 1;\n\nmissing()", "Error in line 3: missing is not defined")]                       // the line that the model has written
    [InlineData("throw new Error('mine')", "mine")]
    [InlineData("def f(x):\n    return x", "Error in line 1: ")]
    [InlineData("  ", "'code' is missing")]
    public void It_says_what_is_wrong_with_it(string code, string part)
    {
        var result = CodeTool.Run(code);
        Assert.True(result.Failed);
        Assert.StartsWith(part, result.Text.Replace("Error in line 1: mine", "mine"));
    }

    [Fact]
    public void It_reaches_nothing()
    {
        foreach (var name in (string[])["require", "process", "fetch", "XMLHttpRequest", "WebSocket", "System", "importNamespace", "clr", "window", "document", "self", "Deno", "WebAssembly"])
            Assert.Equal("undefined", CodeTool.Run($"typeof {name}").Text);
        Assert.Equal("undefined undefined", CodeTool.Run("console.log(typeof console.GetType, typeof console.log.GetType)").Text);
        Assert.True(CodeTool.Run("import('fs').then(() => console.log('there'))").Failed);
        Assert.Equal("undefined", CodeTool.Run("typeof Function('return this')().process").Text);
    }

    [Theory]
    [InlineData("function f() { return f() + 1 } f()")]
    [InlineData("const a = []; while (true) a.push(new Array(1000).fill(1))")]
    [InlineData("let s = 'x'; while (true) s += s")]
    [InlineData("new Array(4294967295).fill(0).length")]
    public void What_has_no_end_is_stopped(string code)
    {
        var result = CodeTool.Run(code);
        Assert.Equal((CodeTool.Broke.Text, true), (result.Text, result.Failed));
    }

    [Fact]
    public void A_loop_without_end_is_stopped_and_what_it_printed_is_kept_within_bounds()
    {
        var clock = Stopwatch.StartNew();
        var result = CodeTool.Run("while (true) console.log('again')");
        Assert.InRange(clock.Elapsed, TimeSpan.Zero, CodeTool.Patience(null));
        Assert.True(result.Failed);
        Assert.StartsWith("again\nagain", result.Text);
        Assert.InRange(result.Text.Length, 1000, 21_000);
    }

    [Fact]
    public async Task It_is_offered_only_where_programs_can_be_run()
    {
        Assert.DoesNotContain(await new OwnTools(TimeProvider.System).ListAsync(), t => t.Name == CodeTool.Name);
        Assert.True((await new OwnTools(TimeProvider.System).UseAsync(CodeTool.Name, """{"code":"1"}""", default)).Failed);
        var tools = new OwnTools(TimeProvider.System, code: new Here());
        Assert.Contains(await tools.ListAsync(), t => t is { Name: CodeTool.Name, Risky: false });
        Assert.Equal("3", (await tools.UseAsync(CodeTool.Name, """{"code":"console.log(1 + 2)"}""", default)).Text);
        Assert.StartsWith("'code' is missing", (await tools.UseAsync(CodeTool.Name, "{}", default)).Text);
    }

    const string Sales = "Region,Day,Amount,Note\nNorth,2026-03-01,\"1,200.50\",\nSouth,2026-03-02,800,late\nNorth,2026-04-01,99.50,\"said \"\"no\"\"\"\nTotal,,\"2,100.00\",\n";

    static ValueTask NoPause() => ValueTask.CompletedTask;

    [Fact]
    public void A_backslash_too_many_is_taken_away_only_where_nothing_can_be_read_with_it()
    {
        Assert.Equal("3", CodeTool.Run("""const a = { "b": [1, 2] }; console.log(a["b"]\.map(x => x)\.reduce((x, y) => x + y))""").Text);
        Assert.Equal("true", CodeTool.Run("""console.log(/[a]\.b/.test('a.b') && !/[a]\.b/.test('axb'))""").Text);
        Assert.Equal("Error in line 1: Invalid or unexpected token It is here: \\.length;", CodeTool.Run("let a = [1]\\.length;\nlet b \\ = 2;").Text);
    }

    [Theory]
    [InlineData("print(1 + 1)", CodeLanguage.Python)]
    [InlineData("2 ** 10", CodeLanguage.Python)]
    [InlineData("total = 0\nfor n in [1, 2]:\n    total += n\nprint(total)", CodeLanguage.Python)]
    [InlineData("import math\nmath.pi", CodeLanguage.Python)]
    [InlineData("x = 5; print(x);", CodeLanguage.Python)]
    [InlineData("s = 'const a = 1;'\nprint(len(s))  # not => JavaScript", CodeLanguage.Python)]
    [InlineData("d = {'a': None}\nif d:\n    print({k: v for k, v in d.items()})", CodeLanguage.Python)]
    [InlineData("console.log(1 + 1)", CodeLanguage.JavaScript)]
    [InlineData("const a = [1, 2];\nconsole.log(a.length);", CodeLanguage.JavaScript)]
    [InlineData("[3, 1, 2].map(n => n * 2)", CodeLanguage.JavaScript)]
    [InlineData("function f(n) {\n  return n < 2 ? n : f(n - 1) + f(n - 2);\n}\nprint(f(10));", CodeLanguage.JavaScript)]
    [InlineData("while (true) {}", CodeLanguage.JavaScript)]
    [InlineData("let total = 0;\nfor (let i = 0; i < 3; i++) {\n  total += i;\n}\ntotal;", CodeLanguage.JavaScript)]
    public void It_sees_which_language_it_is(string code, CodeLanguage language) => Assert.Equal(language, CodeTool.LanguageOf(code));

    [Fact]
    public async Task A_program_calculates_with_the_tables_of_the_chat()
    {
        var tables = await Table.OfAsync(new("1", "sales.csv", [Sales]), NoPause);
        var tool = CodeTool.For(CodeTool.Info, tables);
        Assert.Contains("""tables['sales.csv'] has 3 rows like {"Region":"North","Day":"2026-03-01","Amount":1200.50,"Note":null}.""", tool.Hint);
        Assert.EndsWith("""values = [row['Amount'] for row in tables['sales.csv']]""", tool.Hint);
        Assert.Equal(CodeTool.Info, CodeTool.For(CodeTool.Info, []));
        var box = CodeTool.With(new OwnTools(TimeProvider.System, code: new Here()), new Here(), tables, NoPause);
        async Task<string> SaysAsync(string code) => (await box.UseAsync(CodeTool.Name, System.Text.Json.JsonSerializer.Serialize(new { code }), default)).Text;
        Assert.Equal("1300", await SaysAsync("console.log(tables['sales.csv'].filter(r => r.Region === 'North').reduce((sum, r) => sum + r.Amount, 0))"));
        Assert.Equal("""["2026-04","said \"no\""]""", await SaysAsync("const last = tables['sales.csv'].at(-1); [last.Day.slice(0, 7), last.Note]")); // the row with the total is left out
        Assert.Equal("2 = 2", (await box.UseAsync("calculate", """{"expression":"2"}""", default)).Text); // the others work as before
        Assert.Equal("undefined", CodeTool.Run("typeof tables").Text);
    }

    [Fact]
    public async Task A_long_table_gets_through_and_one_that_is_too_long_is_named_as_missing()
    {
        string Rows(int count) => "Id,Name,Amount\n" + string.Concat(Enumerable.Range(1, count).Select(i => $"{i},Customer {i},{i % 100}.25\n"));
        var clock = Stopwatch.StartNew();
        var tables = await Table.OfAsync(new("1", "long.csv", [Rows(50_000)]), NoPause);
        var box = CodeTool.With(new OwnTools(TimeProvider.System), new Here(), tables, NoPause);
        var result = await box.UseAsync(CodeTool.Name, """{"code":"const all = tables['long.csv']; console.log(all.length, all.map(r => r.Amount).reduce((a, b) => a + b))"}""", default);
        Assert.Equal(("50000 2487500", false), (result.Text, result.Failed));
        Assert.InRange(clock.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(30));
        tables = await Table.OfAsync(new("2", "huge.csv", [Rows(200_000)]), NoPause);
        result = await CodeTool.With(new OwnTools(TimeProvider.System), new Here(), tables, NoPause).UseAsync(CodeTool.Name, """{"code":"typeof tables"}""", default);
        Assert.StartsWith("undefined\n(The tables are too long", result.Text);
    }

    /// <summary>A model is told what the user sees now, and does not describe a chart that it cannot see.</summary>
    [Theory]
    [InlineData("done", "done\n(The user now sees: a.svg, b.csv)")]
    [InlineData("", "(The user now sees: a.svg, b.csv)")]
    public async Task What_a_program_made_goes_with_the_result(string printed, string told)
    {
        List<MadeFile> files = [new("a.svg", "<svg/>"), new("b.csv", "1,2")];
        var result = await new OwnTools(TimeProvider.System, code: new Maker(new(printed, Files: files))).UseAsync(CodeTool.Name, """{"code":"print(1)"}""", default);
        Assert.Equal(told, result.Text);
        Assert.Same(files, result.Files);
    }

    sealed class Maker(CodeResult result) : ICodeRunner { public Task<CodeResult> RunAsync(CodeLanguage language, string code, string? tables, CancellationToken stop) => Task.FromResult(result); }

    sealed class Here : ICodeRunner { public Task<CodeResult> RunAsync(CodeLanguage language, string code, string? tables, CancellationToken stop) => Task.FromResult(CodeTool.Run(code, tables)); }
}
