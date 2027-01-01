using System.Diagnostics;
using BrainSpawn.Brain;
using BrainSpawn.Brain.Python;
using BrainSpawn.Server;
using Xunit;
using Xunit.Abstractions;

namespace BrainSpawn.Desktop.Tests;

/// <summary>A program that a model has written runs in a second BrainSpawn.exe, which ends with it. The real program is started each time.</summary>
public sealed class CodeProcessTests(ITestOutputHelper output) : IClassFixture<CodeProcessTests.Folder>
{
    public sealed class Folder : IDisposable { public void Dispose() { if (Directory.Exists(Kept)) Directory.Delete(Kept, recursive: true); } }

    static readonly string Exe = Path.GetFullPath(Environment.GetEnvironmentVariable("BRAINSPAWN_EXE") ?? Path.Combine(DesktopRig.Root(), "artifacts", "desktop", "BrainSpawn.exe"));
    static readonly string Kept = Path.Combine(Path.GetTempPath(), $"brainspawn-compiled-{Environment.ProcessId}");
    static readonly CodeProcess Code = new(Exe, Path.Combine(Path.GetDirectoryName(Exe)!, "web", "python", PythonPack.File), Kept);

    [Fact]
    public async Task It_runs_and_says_what_was_printed()
    {
        Assert.True(File.Exists(Path.Combine(Path.GetDirectoryName(Code.Program)!, "Jint.dll")), $"{Code.Program} is from before programs could be run. Run tools/build-desktop.sh, or name another one in BRAINSPAWN_EXE.");
        var clock = Stopwatch.StartNew();
        Assert.Equal(new CodeResult("Grüße 世界 🎉 3 4.5"), await Code.RunAsync(CodeLanguage.JavaScript, "console.log('Grüße 世界 🎉', 1 + 2, tables['Käse 🧀'][0].Preis)", """{"Käse 🧀":[{"Preis":4.5}]}""", default));
        output.WriteLine($"{clock.ElapsedMilliseconds} ms");
        var wrong = await Code.RunAsync(CodeLanguage.JavaScript, "console.log('a');\nmissing()", null, default);
        Assert.Equal(("a\nError in line 2: missing is not defined", true), (wrong.Text, wrong.Failed));
    }

    /// <summary>The first time, Python is translated for this processor. Afterwards it is there at once.</summary>
    [Fact]
    public async Task It_runs_python_as_well()
    {
        Assert.True(File.Exists(Path.Combine(Path.GetDirectoryName(Exe)!, "web", "python", PythonPack.File)), $"{Exe} is from before it could run Python. Run tools/build-desktop.sh, or name another one in BRAINSPAWN_EXE.");
        for (var i = 0; i < 3; i++)
        {
            var clock = Stopwatch.StartNew();
            Assert.Equal(new CodeResult("Grüße 世界 🎉 3 4.5"), await Code.RunAsync(CodeLanguage.Python, "print('Grüße 世界 🎉', 1 + 2, tables['Käse 🧀'][0]['Preis'])", """{"Käse 🧀":[{"Preis":4.5}]}""", default));
            output.WriteLine($"{clock.ElapsedMilliseconds} ms");
        }
        var wrong = await Code.RunAsync(CodeLanguage.Python, "print('a')\nmissing()", null, default);
        Assert.Equal(("a\nError in line 2: NameError: name 'missing' is not defined It is here: missing()", true), (wrong.Text, wrong.Failed));
        var made = await Code.RunAsync(CodeLanguage.Python, "import matplotlib.pyplot as plt\nplt.bar(['Grüße', 'b'], [1, 2])\nplt.show()\nopen('raw.bin', 'wb').write(bytes(range(256)))\nprint('done')", null, default);
        Assert.Equal(("done", false), (made.Text, made.Failed));
        Assert.Equal(["chart-1.svg", "raw.bin"], made.Files!.Select(f => f.Name));
        Assert.Contains(">Grüße</text>", made.Files![0].Text);
        Assert.Equal(Enumerable.Range(0, 256).Select(i => (byte)i), made.Files[1].Bytes);
    }

    /// <summary>The first three of them take the process down in which they run, the fourth looks at no clock.</summary>
    [Theory]
    [InlineData("let a = []; for (let i = 0; i < 100000; i++) a = [a]; JSON.stringify(a)")]
    [InlineData("const o = { toString() { return '' + this } }; '' + o")]
    [InlineData("const p = new Proxy({}, { get(t, k, r) { return r[k] } }); p.x")]
    [InlineData("let b = 3n; while (true) b = b * b")]
    [InlineData("while (true) {}")]
    [InlineData("const a = []; while (true) a.push(new Array(1000).fill(1))")]
    [InlineData("while True: pass")]
    [InlineData("print(len(str(10 ** (10 ** 9))))")]
    public async Task Whatever_it_does_ends_with_its_process(string code)
    {
        var clock = Stopwatch.StartNew();
        var result = await Code.RunAsync(CodeTool.LanguageOf(code), code, null, default);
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
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Code.RunAsync(CodeLanguage.JavaScript, "while (true) {}", null, stop.Token));
        Assert.InRange(clock.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(6));
    }
}
