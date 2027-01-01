using System.Diagnostics;
using BrainSpawn.Brain;
using BrainSpawn.Brain.Python;
using Xunit;
using Xunit.Abstractions;

namespace BrainSpawn.Server.Tests;

/// <summary>Starts once for all tests: the first time, Wasmtime needs a while to translate Python for this processor.</summary>
public sealed class Snake : IDisposable
{
    public readonly string Kept = Path.Combine(Path.GetTempPath(), $"brainspawn-python-{Environment.ProcessId}.bin");
    public readonly PythonHost Host;
    public readonly PythonPack Pack;
    public readonly TimeSpan First, Second;

    public Snake()
    {
        using var file = File.OpenRead(Path.Combine(Root(), "src/BrainSpawn.Web/wwwroot/python", PythonPack.File));
        Pack = PythonPack.ReadAsync(file).GetAwaiter().GetResult();
        var clock = Stopwatch.StartNew();
        using (new PythonHost(Pack, Kept)) First = clock.Elapsed;
        clock.Restart();
        Host = new(Pack, Kept);
        Second = clock.Elapsed;
    }

    static string Root()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(folder!.FullName, "BrainSpawn.slnx"))) folder = folder.Parent;
        return folder.FullName;
    }

    public void Dispose() { Host.Dispose(); File.Delete(Kept); }
}

/// <summary>Programs in Python, run for real in WebAssembly.</summary>
public class PythonTests(Snake snake, ITestOutputHelper output) : IClassFixture<Snake>
{
    CodeResult Run(string code, string? tables = null)
    {
        var (result, clock) = (CodeTool.Broke, Stopwatch.StartNew());
        var thread = new Thread(() => result = snake.Host.Run(code, tables), 16 * 1024 * 1024);
        thread.Start();
        thread.Join();
        output.WriteLine($"{clock.ElapsedMilliseconds} ms, {(result.Failed ? "failed" : "fine")}: {(result.Text.Length > 600 ? result.Text[..600] + "..." : result.Text)}");
        return result;
    }

    [Theory]
    [InlineData("print(sum([12.5, 7, 30]))", "49.5")]
    [InlineData("print('strawberry'.count('r'))", "3")]
    [InlineData("import datetime\nprint((datetime.date(2026, 10, 17) - datetime.date(2024, 3, 3)).days)", "958")]
    [InlineData("from datetime import datetime\nprint(datetime(2027, 1, 1).strftime('%A'))", "Friday")]
    [InlineData("import statistics, math\nprint(statistics.median([3, 1, 2]), math.factorial(20))", "2 2432902008176640000")]
    [InlineData("from decimal import Decimal\nfrom fractions import Fraction\nprint(Decimal('0.1') + Decimal('0.2'), Fraction(1, 3) + Fraction(1, 6))", "0.3 1/2")]
    [InlineData("import re, json, csv, io, collections, itertools, random, string, textwrap, hashlib\nprint(json.dumps(collections.Counter('hello').most_common(1)))", "[[\"l\", 2]]")]
    [InlineData("def main():\n    print('Grüße, 世界 🐍')\n\nif __name__ == '__main__':\n    main()", "Grüße, 世界 🐍")]
    [InlineData("from dataclasses import dataclass\n@dataclass\nclass P:\n    x: int\nprint(P(3))", "P(x=3)")]
    [InlineData("2 + 3", "5")]
    [InlineData("print('a')\n[1, 2]", "a")]
    [InlineData("print('a')\n'b'", "a\n(result) b")]
    [InlineData("x = [3, 1, 2]\nsorted(x)", "[1, 2, 3]")]
    [InlineData("import time\nt = time.time()\ntime.sleep(3600)\nprint(round((time.time() - t) / 60))", "60")]
    [InlineData("open('notes.txt', 'w').write('kept')\nprint(open('notes.txt').read())", "kept")]
    [InlineData("import os\nos.makedirs('a/b')\nopen('a/b/c.txt', 'w').close()\nos.rename('a/b/c.txt', 'a/d.txt')\nprint(sorted(os.listdir('a')), os.path.exists('a/b/c.txt'), os.path.getsize('a/d.txt'))", "['b', 'd.txt'] False 0")]
    public void It_runs_what_models_write(string code, string expected) => Assert.Equal(new(expected), Run(code));

    [Theory]
    [InlineData("a = 1\nprint(a / 0)", "Error in line 2: ZeroDivisionError: division by zero It is here: print(a / 0)")]
    [InlineData("print('before')\ndef f(x):\n    return x['a']\nf({})", "before\nError in line 3: KeyError: 'a' It is here: return x['a']")]
    [InlineData("for i in range(3)\n    print(i)", "Error in line 1: SyntaxError: expected ':' It is here: for i in range(3)")]
    [InlineData("import numpy as np", "ModuleNotFoundError: No module named 'numpy' It is here: import numpy as np\nOnly Python's own library is here")]
    [InlineData("name = input('Your name? ')", "Nobody can type anything in")]
    [InlineData("import sys\nsys.exit('no such day')", "no such day")]
    [InlineData("import statistics\nstatistics.mean([])", "Error in line 2: StatisticsError")]
    public void Errors_say_where_and_what(string code, string expected)
    {
        var result = Run(code);
        Assert.True(result.Failed);
        Assert.Contains(expected, result.Text);
    }

    [Theory]
    [InlineData("def f(n): return f(n + 1)\nf(0)", "RecursionError")]
    [InlineData("import sys\nsys.setrecursionlimit(10**9)\ndef f(n): return f(n + 1)\nf(0)", "")]
    [InlineData("x = []\nfor _ in range(10**6): x = [x]\nprint(repr(x))", "")]
    [InlineData("x = 'a' * (2 * 10**9)", "MemoryError")]
    [InlineData("x = []\nwhile True: x.append('a' * 10**7)", "MemoryError")]
    [InlineData("f = open('big', 'wb')\nwhile True: f.write(b'x' * 10**7)", "OSError")]
    [InlineData("print(eval('(' * 5000 + ')' * 5000))", "")]
    [InlineData("import os\nos._exit(3)", "")]
    [InlineData("import os\nos.abort()", "")]
    [InlineData("import socket\nsocket.create_connection(('example.com', 80), 2)", "Error")]
    [InlineData("import urllib.request\nurllib.request.urlopen('https://example.com')", "Error")]
    [InlineData("import subprocess\nsubprocess.run(['cmd'])", "Error")]
    [InlineData("import threading\nthreading.Thread(target=print).start()", "can't start new thread")]
    [InlineData("print(open('C:/Windows/win.ini').read())", "FileNotFoundError")]
    [InlineData("print(open('/../../../../Windows/win.ini').read())", "FileNotFoundError")]
    [InlineData("import ctypes", "ModuleNotFoundError")]
    public void Nothing_gets_out_and_nothing_breaks(string code, string expected)
    {
        var result = Run(code);
        Assert.True(result.Failed);
        Assert.Contains(expected, result.Text);
        Assert.Equal(new("still here"), Run("print('still here')"));
    }

    [Fact]
    public void It_sees_nothing_of_this_computer()
    {
        var result = Run("import os, sys\nfound = []\nfor at, folders, files in os.walk('/'): found += [at.rstrip('/') + '/' + f for f in files]\nprint(sorted(found), dict(os.environ), sys.argv, sys.platform)");
        Assert.Equal("['/lib/python3.14/lib-dynload/.here', '/lib/python3.14/os.py', '/lib/python314.zip', '/program.py'] {} ['-c'] wasi", result.Text);
    }

    [Fact]
    public void A_program_gets_the_tables()
    {
        var result = Run("rows = tables['sales.csv']\nprint(len(rows), sum(r['amount'] for r in rows), rows[1]['day'])", """{"sales.csv":[{"day":"2026-12-30","amount":2.5},{"day":"2026-12-31","amount":4}]}""");
        Assert.Equal(new("2 6.5 2026-12-31"), result);
    }

    [Fact]
    public void What_is_printed_has_an_end()
    {
        var result = Run("for i in range(50000): print(i)");
        Assert.False(result.Failed);
        Assert.EndsWith("(more was printed, and left out)", result.Text);
        Assert.InRange(result.Text.Length, 19_000, 21_000);
    }

    [Fact]
    public void Two_programs_know_nothing_of_each_other()
    {
        Run("import builtins\nbuiltins.secret = 1\nopen('left.txt', 'w').write('x')");
        Assert.Equal(new("False False"), Run("import builtins, os\nprint(hasattr(builtins, 'secret'), os.path.exists('left.txt'))"));
    }

    [Fact]
    public void It_is_translated_for_this_processor_only_once()
    {
        output.WriteLine($"first {snake.First.TotalSeconds:0.0} s, then {snake.Second.TotalMilliseconds:0} ms, {new FileInfo(snake.Kept).Length:N0} bytes");
        Assert.True(snake.Second < snake.First / 4);
    }
}
