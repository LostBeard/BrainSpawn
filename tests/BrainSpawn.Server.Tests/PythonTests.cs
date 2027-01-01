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
        Assert.Equal("['/lib/python3.14/lib-dynload/.here', '/lib/python3.14/matplotlib/__init__.py', '/lib/python3.14/matplotlib/pyplot.py', '/lib/python3.14/os.py', '/lib/python314.zip', '/program.py'] {} ['-c'] wasi", result.Text);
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
    public void What_a_program_writes_is_for_the_user()
    {
        var result = Run("open('notes.txt', 'w').write('kept 🐍')\nopen('raw.bin', 'wb').write(bytes([0, 255, 1]))\nprint('done')");
        Assert.Equal("done", result.Text);
        Assert.Equal([new MadeFile("notes.txt", "kept 🐍"), new MadeFile("raw.bin", "AP8B", Coded: true)], result.Files!);
        result = Run("for i in range(10): open(f'{i}.txt', 'w').write('x' * (400_000 if i == 0 else 1))");
        Assert.Equal(("(2 of its files can't be shown: at most 8, each of 300 KB)", 8), (result.Text, result.Files!.Count));
    }

    public static TheoryData<string, string> Charts => new()
    {
        { "columns", "import matplotlib.pyplot as plt\nregions = ['North', 'South', 'East', 'West']\nsales = [12500, 9800.5, 15250, 7300]\nplt.figure(figsize=(8, 5))\nplt.bar(regions, sales, color='skyblue')\nplt.title('Sales by region')\nplt.xlabel('Region')\nplt.ylabel('Sales in dollars')\nplt.show()" },
        { "line", "import matplotlib.pyplot as plt\nfrom datetime import date, timedelta\nimport math\ndays = [date(2026, 1, 1) + timedelta(days=i) for i in range(240)]\nplt.plot(days, [50 + 20 * math.sin(i / 25) + i / 10 for i in range(240)])\nplt.title('Visitors a day')\nplt.ylabel('Visitors')\nplt.grid(True)\nplt.tight_layout()\nplt.savefig('visitors.png', dpi=300)\nplt.show()" },
        { "lines", "import matplotlib.pyplot as plt\nfig, ax = plt.subplots(figsize=(10, 6))\nmonths = ['Jan', 'Feb', 'Mar', 'Apr', 'May', 'Jun']\nfor name, values in {'Laptops': [30, 42, 38, 51, 60, 72], 'Phones': [55, 50, 52, 47, 49, 44], 'Tablets': [12, 15, 14, 18, 17, 21]}.items(): ax.plot(months, values, marker='o', label=name)\nax.axhline(40, color='r', linestyle='--', label='Goal')\nax.set_title('Units sold')\nax.legend()\nplt.show()" },
        { "grouped", "import matplotlib.pyplot as plt\nx = range(4)\nwidth = 0.35\nfig, ax = plt.subplots()\nax.bar([i - width / 2 for i in x], [20, 34, 30, 35], width, label='2025')\nax.bar([i + width / 2 for i in x], [25, 32, 34, 20], width, label='2026')\nax.set_xticks(list(x))\nax.set_xticklabels(['Q1', 'Q2', 'Q3', 'Q4'])\nax.set_title('Orders by quarter')\nax.legend()\nplt.show()" },
        { "stacked", "import matplotlib.pyplot as plt\ndays = ['Mon', 'Tue', 'Wed', 'Thu', 'Fri']\na, b = [5, 7, 6, 8, 9], [3, 2, 4, 3, 5]\nplt.bar(days, a, label='Coffee')\nplt.bar(days, b, bottom=a, label='Tea')\nplt.legend()\nplt.title('Cups a day')\nplt.show()" },
        { "flat", "import matplotlib.pyplot as plt\nnames = ['A customer with quite a long name', 'Müller & Söhne', '東京商事', 'Smith', 'O\\'Brien <b>']\nplt.barh(names, [320, 210, 150, 95, -40])\nplt.title('Open invoices')\nplt.gca().invert_yaxis()\nplt.show()" },
        { "histogram", "import matplotlib.pyplot as plt, random\nrandom.seed(4)\nplt.hist([random.gauss(170, 9) for _ in range(800)], bins=24, edgecolor='black')\nplt.title('Heights')\nplt.xlabel('Height in cm')\nplt.ylabel('People')\nplt.show()" },
        { "points", "import matplotlib.pyplot as plt, random\nrandom.seed(2)\nx = [random.uniform(0, 10) for _ in range(60)]\nplt.scatter(x, [2.1 * v + random.gauss(0, 2) for v in x], alpha=0.6)\nplt.plot([0, 10], [0, 21], 'r--')\nplt.title('Advertising and sales')\nplt.xlabel('Spent')\nplt.show()" },
        { "pie", "import matplotlib.pyplot as plt\nplt.pie([45, 25, 20, 10], labels=['Rent', 'Food', 'Travel', 'Other'], autopct='%1.1f%%', startangle=90)\nplt.axis('equal')\nplt.title('Where the money goes')\nplt.show()" },
        { "two", "import matplotlib.pyplot as plt\nfig, axes = plt.subplots(1, 2, figsize=(12, 5))\naxes[0].plot([1, 2, 3, 4], [1, 4, 9, 16])\naxes[0].set_title('Squares')\naxes[1].bar(['a', 'b'], [3000000, 1250000])\naxes[1].set_title('Millions')\nfig.suptitle('Two at once')\nplt.show()" },
        { "crowd", "import matplotlib.pyplot as plt, random\nrandom.seed(3)\nplt.scatter([random.gauss(0, 1) for _ in range(4000)], [random.gauss(0, 1) for _ in range(4000)])\nplt.plot([i / 10000 - 3 for i in range(60000)], [random.gauss(-5, 0.3) for _ in range(60000)])\nplt.title('Four thousand points')\nplt.show()" },
        { "many", "import matplotlib.pyplot as plt\nplt.bar([f'Product {i}' for i in range(40)], [(i * 37) % 23 + 1 for i in range(40)])\nplt.xticks(rotation=90)\nplt.title('Forty products')\nplt.show()" },
    };

    [Theory, MemberData(nameof(Charts))]
    public void Programs_draw_charts_as_models_have_learned(string name, string code)
    {
        var result = Run(code);
        Assert.False(result.Failed);
        var chart = Assert.Single(result.Files!);
        Assert.Equal("image/svg+xml", chart.Picture);
        Assert.Equal((name == "line" ? "visitors.svg" : "chart-1.svg", ""), (chart.Name, result.Text));
        System.Xml.Linq.XDocument.Parse(chart.Narrow!);
        System.Xml.Linq.XDocument.Parse(chart.Text); // every name in it is written so that nothing breaks
        Assert.DoesNotContain("nan", chart.Text);
        if (Environment.GetEnvironmentVariable("BRAINSPAWN_SHOTS") is { Length: > 0 } folder) File.WriteAllText(Path.Combine(folder, $"chart-{name}.svg"), chart.Text);
        if (Environment.GetEnvironmentVariable("BRAINSPAWN_SHOTS") is { Length: > 0 } same) File.WriteAllText(Path.Combine(same, $"chart-{name}-narrow.svg"), chart.Narrow);
    }

    [Theory]
    [InlineData("import matplotlib.pyplot as plt\nplt.contourf([[1]])", "This small matplotlib has no \"contourf\". It can draw: plot, bar,")]
    [InlineData("import matplotlib.pyplot as plt\nplt.plot([1, 2], [1, 2, 3])", "Error in line 2: ValueError: plot: x has 2 values and y has 3")]
    [InlineData("import matplotlib.pyplot as plt\nax = plt.gca()\nax.twinx()", "Draw two charts")]
    public void A_chart_that_cannot_be_drawn_says_why(string code, string why)
    {
        var result = Run(code);
        Assert.True(result.Failed);
        Assert.Contains(why, result.Text);
    }

    [Fact]
    public void It_is_translated_for_this_processor_only_once()
    {
        output.WriteLine($"first {snake.First.TotalSeconds:0.0} s, then {snake.Second.TotalMilliseconds:0} ms, {new FileInfo(snake.Kept).Length:N0} bytes");
        Assert.True(snake.Second < snake.First / 4);
    }
}
