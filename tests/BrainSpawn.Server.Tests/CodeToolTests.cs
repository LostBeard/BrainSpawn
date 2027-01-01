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
        Assert.InRange(clock.Elapsed, TimeSpan.Zero, CodeTool.Patience);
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

    sealed class Here : ICodeRunner { public Task<CodeResult> RunAsync(string code, CancellationToken stop) => Task.FromResult(CodeTool.Run(code)); }
}
