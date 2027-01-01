using System.Diagnostics;
using BrainSpawn.Brain;
using Xunit;
using Xunit.Abstractions;

namespace BrainSpawn.Desktop.Tests;

/// <summary>A program that a model has written runs in a second BrainSpawn.exe, which ends with it. The real program is started each time.</summary>
public sealed class CodeProcessTests(ITestOutputHelper output)
{
    static readonly CodeProcess Code = new(Path.GetFullPath(Environment.GetEnvironmentVariable("BRAINSPAWN_EXE") ?? Path.Combine(DesktopRig.Root(), "artifacts", "desktop", "BrainSpawn.exe")), CodeProcess.Argument);

    [Fact]
    public async Task It_runs_and_says_what_was_printed()
    {
        Assert.True(File.Exists(Path.Combine(Path.GetDirectoryName(Code.Program)!, "Jint.dll")), $"{Code.Program} is from before programs could be run. Run tools/build-desktop.sh, or name another one in BRAINSPAWN_EXE.");
        var clock = Stopwatch.StartNew();
        Assert.Equal(new CodeResult("Grüße 世界 🎉 3 4.5"), await Code.RunAsync("console.log('Grüße 世界 🎉', 1 + 2, tables['Käse 🧀'][0].Preis)", """{"Käse 🧀":[{"Preis":4.5}]}""", default));
        output.WriteLine($"{clock.ElapsedMilliseconds} ms");
        var wrong = await Code.RunAsync("console.log('a');\nmissing()", null, default);
        Assert.Equal(("a\nError in line 2: missing is not defined", true), (wrong.Text, wrong.Failed));
    }

    /// <summary>The first three of them take the process down in which they run, the fourth looks at no clock.</summary>
    [Theory]
    [InlineData("let a = []; for (let i = 0; i < 100000; i++) a = [a]; JSON.stringify(a)")]
    [InlineData("const o = { toString() { return '' + this } }; '' + o")]
    [InlineData("const p = new Proxy({}, { get(t, k, r) { return r[k] } }); p.x")]
    [InlineData("let b = 3n; while (true) b = b * b")]
    [InlineData("while (true) {}")]
    [InlineData("const a = []; while (true) a.push(new Array(1000).fill(1))")]
    public async Task Whatever_it_does_ends_with_its_process(string code)
    {
        var clock = Stopwatch.StartNew();
        var result = await Code.RunAsync(code, null, default);
        output.WriteLine($"{clock.Elapsed.TotalSeconds:0.0} s: {result.Text}");
        Assert.True(result.Failed);
        Assert.Contains("was stopped", result.Text);
        Assert.InRange(clock.Elapsed, TimeSpan.Zero, CodeTool.Patience(null) + TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task The_user_can_stop_it()
    {
        using var stop = new CancellationTokenSource(1500);
        var clock = Stopwatch.StartNew();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Code.RunAsync("while (true) {}", null, stop.Token));
        Assert.InRange(clock.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(6));
    }
}
