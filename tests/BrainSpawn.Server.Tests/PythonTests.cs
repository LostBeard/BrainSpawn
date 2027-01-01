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
    [InlineData("import pandas as pd", "ModuleNotFoundError: No module named 'pandas' It is here: import pandas as pd\nOnly Python's own library is here")]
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
        Assert.Equal("['/lib/python3.14/lib-dynload/.here', '/lib/python3.14/matplotlib/__init__.py', '/lib/python3.14/matplotlib/pyplot.py', '/lib/python3.14/numpy/__init__.py', '/lib/python3.14/numpy/linalg.py', '/lib/python3.14/numpy/random.py', '/lib/python3.14/os.py', '/lib/python314.zip', '/program.py'] {} ['-c'] wasi", result.Text);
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

    /// <summary>The small numpy counts as numpy does, and prints arrays as it does. (There is no real one here to compare with: what stands here is known from its use, or worked out by hand.) Single numbers are Python's own.</summary>
    [Theory]
    [InlineData("np.array([1, 2, 3])", "[1 2 3]")]
    [InlineData("np.array([1.5, 2, 3])", "[1.5 2.  3. ]")]
    [InlineData("np.linspace(2.0, 3.0, num=5)", "[2.   2.25 2.5  2.75 3.  ]")]
    [InlineData("np.arange(6).reshape(2, 3)", "[[0 1 2]\n [3 4 5]]")]
    [InlineData("np.arange(6).reshape(2, 3).T", "[[0 3]\n [1 4]\n [2 5]]")]
    [InlineData("repr(np.arange(3.0))", "array([0., 1., 2.])")]
    [InlineData("repr(np.arange(4).reshape(2, 2))", "array([[0, 1],\n       [2, 3]])")]
    [InlineData("np.array([0.1, 1000.5])", "[1.0000e-01 1.0005e+03]")]
    [InlineData("np.array([1/3, 2/3])", "[0.33333333 0.66666667]")]
    [InlineData("np.array([True, False])", "[ True False]")]
    [InlineData("np.array(['a', 'bcd'])", "['a' 'bcd']")]
    [InlineData("np.array([np.nan, 1, -np.inf])", "[ nan   1. -inf]")]
    [InlineData("np.zeros((2, 2))", "[[0. 0.]\n [0. 0.]]")]
    [InlineData("np.arange(2000)", "[   0    1    2 ... 1997 1998 1999]")]
    [InlineData("np.arange(30)", "[ 0  1  2  3  4  5  6  7  8  9 10 11 12 13 14 15 16 17 18 19 20 21 22 23\n 24 25 26 27 28 29]")]
    [InlineData("np.arange(8).reshape(2, 2, 2)", "[[[0 1]\n  [2 3]]\n\n [[4 5]\n  [6 7]]]")]
    [InlineData("np.array([1, 2, 3]) * 2 + np.array([10, 20, 30])", "[12 24 36]")]
    [InlineData("np.array([[1], [2]]) + np.array([10, 20])", "[[11 21]\n [12 22]]")]
    [InlineData("2 ** np.arange(5), 1 / np.array([2, 4]), np.array([7, -7]) // 2, np.array([7, -7]) % 3", "(array([ 1,  2,  4,  8, 16]), array([0.5 , 0.25]), array([ 3, -4]), array([1, 2]))")]
    [InlineData("np.array([1.0, -1.0, 0.0]) / 0", "[ inf -inf  nan]")]
    [InlineData("np.mean([[1, 2], [3, 4]]), np.mean([[1, 2], [3, 4]], axis=0), np.mean([[1, 2], [3, 4]], axis=1)", "(2.5, array([2., 3.]), array([1.5, 3.5]))")]
    [InlineData("np.std([1, 2, 3, 4]), np.std([1, 2, 3, 4], ddof=1), np.var([[1, 2], [3, 4]])", "(1.118033988749895, 1.2909944487358056, 1.25)")]
    [InlineData("np.percentile([1, 2, 3, 4], 25), np.median([3, 1, 2]), np.percentile([1, 2, 3, 4, 5], [50, 90])", "(1.75, 2.0, array([3. , 4.6]))")]
    [InlineData("np.arange(12).reshape(3, 4)[1:, ::2]", "[[ 4  6]\n [ 8 10]]")]
    [InlineData("np.arange(12).reshape(3, 4)[:, 1], np.arange(12).reshape(3, 4)[-1], np.arange(12).reshape(3, 4)[2, 3]", "(array([1, 5, 9]), array([ 8,  9, 10, 11]), 11)")]
    [InlineData("np.arange(6)[np.arange(6) % 2 == 0], np.arange(6)[[3, 0]], np.arange(6)[::-1]", "(array([0, 2, 4]), array([3, 0]), array([5, 4, 3, 2, 1, 0]))")]
    [InlineData("np.array([[1, 2], [3, 4]]) @ np.array([[5, 6], [7, 8]]), np.dot([1, 2, 3], [4, 5, 6])", "(array([[19, 22],\n       [43, 50]]), 32)")]
    [InlineData("np.cumsum([1, 2, 3]), np.diff([1, 4, 9]), np.prod([2, 3, 4]), np.cumsum([[1, 2], [3, 4]], axis=0).tolist()", "(array([1, 3, 6]), array([3, 5]), 24, [[1, 2], [4, 6]])")]
    [InlineData("np.argsort([3, 1, 2]), np.sort([[3, 1], [2, 0]]), np.argmax([1, 9, 3]), np.sort([[3, 1], [2, 0]], axis=0).tolist()", "(array([1, 2, 0]), array([[1, 3],\n       [0, 2]]), 1, [[2, 0], [3, 1]])")]
    [InlineData("np.unique([3, 1, 3, 2], return_counts=True)", "(array([1, 2, 3]), array([1, 1, 2]))")]
    [InlineData("np.where(np.array([1, 5, 3]) > 2, 'big', 'small'), np.where([0, 1, 1])", "(array(['small', 'big', 'big']), (array([1, 2]),))")]
    [InlineData("np.histogram([1, 2, 1], bins=[0, 1, 2, 3])", "(array([0, 2, 1]), array([0, 1, 2, 3]))")]
    [InlineData("np.concatenate([[1, 2], [3]]), np.vstack([[1, 2], [3, 4]]).tolist(), np.hstack([[1], [2]]), np.column_stack([[1, 2], [3, 4]]).tolist()", "(array([1, 2, 3]), [[1, 2], [3, 4]], array([1, 2]), [[1, 3], [2, 4]])")]
    [InlineData("[g.tolist() for g in np.meshgrid([1, 2, 3], [4, 5])]", "[[[1, 2, 3], [1, 2, 3]], [[4, 4, 4], [5, 5, 5]]]")]
    [InlineData("np.round(np.polyfit([0, 1, 2, 3], [1, 3, 5, 7], 1), 6) + 0.0, np.polyval([2, 1], 10), np.interp(2.5, [1, 2, 3], [3, 2, 0])", "(array([2., 1.]), 21, 1.0)")]
    [InlineData("np.round(np.linalg.solve([[3, 1], [1, 2]], [9, 8]), 9), round(np.linalg.det([[1, 2], [3, 4]]), 9), np.linalg.norm([3, 4])", "(array([2., 3.]), -2.0, 5.0)")]
    [InlineData("np.round(np.linalg.eigh([[2, 1], [1, 2]])[0], 9), np.round(np.linalg.inv([[1, 2], [3, 4]]), 9).tolist()", "(array([1., 3.]), [[-2.0, 1.0], [1.5, -0.5]])")]
    [InlineData("np.round(np.corrcoef([1, 2, 3], [2, 4, 7]), 4).tolist(), np.cov([1, 2, 3], [2, 4, 7]).tolist()", "([[1.0, 0.9934], [0.9934, 1.0]], [[1.0, 2.5], [2.5, 6.333333333333333]])")]
    [InlineData("np.tile([1, 2], 2), np.repeat([1, 2], 2), np.outer([1, 2], [3, 4]).tolist(), np.eye(2).tolist(), np.roll([1, 2, 3], 1)", "(array([1, 2, 1, 2]), array([1, 1, 2, 2]), [[3, 4], [6, 8]], [[1.0, 0.0], [0.0, 1.0]], array([3, 1, 2]))")]
    [InlineData("np.sin(np.pi / 2), np.sqrt([1, 4, 9]), np.log(0), np.sqrt(-1), np.exp(1)", "(1.0, array([1., 2., 3.]), -inf, nan, 2.718281828459045)")]
    [InlineData("np.array([1, 2]).dtype, np.array([1.0]).dtype, np.array([1.7]).astype(int), np.array([[1, 2]]).shape, np.array([1, 2]).sum()", "(dtype('int64'), dtype('float64'), array([1]), (1, 2), 3)")]
    [InlineData("np.array([1, 2]) == np.array([1, 3]), (np.array([1, 2]) == [1, 2]).all(), np.allclose([0.1 + 0.2], [0.3]), np.isnan([1, np.nan])", "(array([ True, False]), True, True, array([False,  True]))")]
    [InlineData("np.sum(np.ones((2, 3, 4)), axis=(0, 2)), np.ones((2, 3, 4)).sum(axis=1).shape, np.arange(24).reshape(2, 3, 4).transpose(2, 0, 1)[3, 1, 2]", "(array([8., 8., 8.]), (2, 4), 23)")]
    public void The_small_numpy_counts_and_prints_as_numpy(string code, string expected) => Assert.Equal(expected, Run($"import numpy as np\nprint(({code}))").Text);

    /// <summary>A slice is the same numbers, a choice of places is a copy; and whole numbers stay whole.</summary>
    [Fact]
    public void The_small_numpy_shares_numbers_as_numpy()
    {
        var result = Run("""
            import numpy as np
            a = np.arange(10)
            a[2:5] = 0
            b = a[5:8]; b[0] = 99; b += 1
            c = a[[0, 1]]; c[0] = -5
            m = np.zeros((3, 3), dtype=int)
            m[1, :] = [1, 2, 3]; m[:, 0] += 5; m.T[2, 0] = 8; m[m == 0] = -1
            d = np.array([1, 2, 3]); d[0] = 2.9
            e = d.reshape(3, 1); e[2, 0] = 7
            print(a, m.tolist(), d)
            rng = np.random.default_rng(1)
            x = rng.normal(5, 2, size=20000)
            print(abs(x.mean() - 5) < 0.1, abs(x.std() - 2) < 0.1, rng.integers(1, 7, size=(2, 3)).shape, sorted(rng.permutation(4).tolist()))
            np.random.seed(0); y = np.random.rand(3); np.random.seed(0); print((y == np.random.rand(3)).all(), abs(np.random.poisson(900, 500).mean() - 900) < 10)
            """);
        Assert.Equal("[  0   1   0   0   0 100   7   8   8   9] [[5, -1, 8], [6, 2, 3], [5, -1, -1]] [2 2 7]\nTrue True (2, 3) [0, 1, 2, 3]\nTrue True", result.Text);
    }

    [Theory]
    [InlineData("np.array([1, 2, 3]) + np.array([1, 2])", "ValueError: operands could not be broadcast together with shapes (3,) (2,)")]
    [InlineData("np.arange(3)[5]", "IndexError: index 5 is out of bounds for axis 0 with size 3")]
    [InlineData("np.arange(6).reshape(4, 2)", "ValueError: cannot reshape array of size 6 into shape (4,2)")]
    [InlineData("np.array([[1, 2], [3]])", "ValueError: setting an array element with a sequence. The requested array has an inhomogeneous shape after 1 dimensions.")]
    [InlineData("np.fft.fft([1, 2])", "AttributeError: This small numpy has no \"fft\".")]
    [InlineData("np.array([1], dtype=np.uint8)", "AttributeError: This small numpy has no \"uint8\".")]
    [InlineData("bool(np.array([1, 2]))", "ValueError: The truth value of an array with more than one element is ambiguous.")]
    [InlineData("np.linalg.inv([[1, 2], [2, 4]])", "LinAlgError: Singular matrix")]
    [InlineData("np.arange(3).__iadd__(0.5)", "TypeError: Cannot cast the result from")]
    public void What_the_small_numpy_cannot_do_it_says(string code, string why)
    {
        var result = Run($"import numpy as np\nprint({code})");
        Assert.True(result.Failed);
        Assert.Contains(why, result.Text);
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
        { "waves", "import numpy as np\nimport matplotlib.pyplot as plt\nx = np.linspace(0, 2 * np.pi, 100)\nplt.plot(x, np.sin(x), label='sin(x)')\nplt.plot(x, np.cos(x), label='cos(x)')\nplt.axhline(0, color='black', linewidth=0.5)\nplt.legend()\nplt.title('Sine and cosine')\nplt.grid(True)\nplt.show()" },
        { "square", "import numpy as np\nimport matplotlib.pyplot as plt\nx = np.linspace(-5, 5, 1000)\nplt.plot(x, x ** 2)\nplt.title('y = x squared')\nplt.ylabel('y')\nplt.show()" },
        { "bell", "import numpy as np\nimport matplotlib.pyplot as plt\nnp.random.seed(42)\ndata = np.random.normal(0, 1, 500)\nplt.hist(data, bins=30, alpha=0.7, color='blue', edgecolor='black')\nplt.title('Normal distribution')\nplt.show()" },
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
