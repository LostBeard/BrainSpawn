using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace BrainSpawn.Brain.Python;

/// <summary>Python itself, made for WebAssembly: the program, and its own library as one file. Made by tools/PythonPack.</summary>
public sealed record PythonPack(byte[] Program, byte[] Library)
{
    /// <summary>Of the file, beside the page and in the folder of the app.</summary>
    public const string File = "python-3.14.bin";

    /// <param name="packed">With gzip: .NET cannot open Brotli in a browser.</param>
    public static async Task<PythonPack> ReadAsync(Stream packed, CancellationToken stop = default)
    {
        await using var open = new GZipStream(packed, CompressionMode.Decompress);
        var head = new byte[8];
        await open.ReadExactlyAsync(head, stop);
        var pack = new PythonPack(new byte[BinaryPrimitives.ReadInt32LittleEndian(head)], new byte[BinaryPrimitives.ReadInt32LittleEndian(head.AsSpan(4))]);
        await open.ReadExactlyAsync(pack.Program, stop);
        await open.ReadExactlyAsync(pack.Library, stop);
        return pack;
    }

    public void Write(Stream into)
    {
        using var packing = new GZipStream(into, CompressionLevel.SmallestSize, leaveOpen: true);
        var head = new byte[8];
        BinaryPrimitives.WriteInt32LittleEndian(head, Program.Length);
        BinaryPrimitives.WriteInt32LittleEndian(head.AsSpan(4), Library.Length);
        packing.Write(head);
        packing.Write(Program);
        packing.Write(Library);
    }
}

/// <summary>A program in Python, as a model writes it: what it gets, and what is told of it afterwards. Who runs it gives its memory (<see cref="Wasi"/>).</summary>
public static class PythonProgram
{
    const string Result = "result.txt";

    /// <summary>It runs the program like a notebook does: the value of a last line that prints nothing is shown as well. Errors name the line and what stands there, because models send the same program again when they only learn what was wrong.</summary>
    const string Start = """
        import sys
        def start():
            import builtins, types
            sys.stderr = sys.stdout
            sys.stdout.reconfigure(line_buffering=False, errors='replace')
            sys.setrecursionlimit(1000)
            code = open('/program.py', encoding='utf-8').read()
            module = types.ModuleType('__main__')
            sys.modules['__main__'] = module
            its = module.__dict__
            try: tables = open('/tables.json', encoding='utf-8')
            except FileNotFoundError: pass
            else:
                import json
                with tables: its['tables'] = json.load(tables)
            def told(line, error):
                lines = code.split('\n')
                here = lines[line - 1].strip()[:80] if line and 0 < line <= len(lines) else ''
                name = type(error).__name__
                print('Error' + (f' in line {line}' if line else '') + f': {name}' + (f': {error.msg if isinstance(error, SyntaxError) else error}' if str(error) else '') + (f' It is here: {here}' if here else ''))
                if isinstance(error, ModuleNotFoundError): print("Only Python's own library is here, such as math, statistics, datetime, collections, itertools, re, json and csv, a small numpy, and a small matplotlib.pyplot for charts. Nothing can be installed.")
                if isinstance(error, EOFError): print('Nobody can type anything in. Write the values into the program.')
                return 1
            try:
                whole = compile(code, '<program>', 'exec', 0x400, dont_inherit=True)
                last = None
                if whole.body and type(whole.body[-1]).__name__ == 'Expr':
                    import _ast
                    last = compile(_ast.Expression(whole.body.pop().value), '<program>', 'eval', dont_inherit=True)
                whole = compile(whole, '<program>', 'exec', dont_inherit=True)
            except SyntaxError as error: return told(error.lineno, error)
            except (ValueError, RecursionError, MemoryError) as error: return told(None, error)
            try:
                exec(whole, its)
                value = eval(last, its) if last else None
                if 'matplotlib.pyplot' in sys.modules: sys.modules['matplotlib.pyplot']._finish()
                if value is not None and not type(value).__module__.startswith('matplotlib'):
                    with open('/result.txt', 'w', encoding='utf-8', errors='replace') as out: out.write(('+' if isinstance(value, (str, int, float, complex)) else '-') + (value if isinstance(value, str) else repr(value)))
                return 0
            except SystemExit as error:
                if error.code is None or error.code == 0: return 0
                print(error.code if isinstance(error.code, str) else f'The program ended itself with {error.code}.')
                return 1
            except BaseException as error:
                line, at = None, error.__traceback__
                while at:
                    if at.tb_frame.f_code.co_filename == '<program>': line = at.tb_lineno
                    at = at.tb_next
                return told(line, error)
        ended = start()
        sys.stdout.flush()
        sys.exit(ended)
        """;

    /// <summary>With these it starts. It looks at nothing that the computer has set for a Python of its own.</summary>
    public static readonly string[] Arguments = ["python", "-I", "-S", "-B", "-X", "utf8", "-c", Start];

    public const int MostPrinted = 20_000;
    public const long MostFiles = 64_000_000;

    /// <summary>Our own: a small matplotlib, which draws SVG, and a small numpy.</summary>
    static readonly (string Name, byte[] Bytes)[] Own = [.. typeof(PythonProgram).Assembly.GetManifestResourceNames().Where(name => name.StartsWith("python/", StringComparison.Ordinal)).Select(name =>
    {
        using var from = typeof(PythonProgram).Assembly.GetManifestResourceStream(name)!;
        using var to = new MemoryStream();
        from.CopyTo(to);
        return (name["python/".Length..].Replace('\\', '/'), to.ToArray());
    })];

    const string Narrow = ".narrow/"; // pyplot.py puts the charts for phones there

    /// <summary>What it finds when it starts.</summary>
    public static void Prepare(Wasi world, PythonPack pack, string code, string? tables)
    {
        world.Give("lib/python314.zip", pack.Library);
        world.Give("lib/python3.14/os.py", []); // by these two it finds its library
        world.Give("lib/python3.14/lib-dynload/.here", []);
        foreach (var (name, bytes) in Own) world.Give("lib/python3.14/" + name, bytes);
        world.Give("program.py", Encoding.UTF8.GetBytes(code));
        if (tables is not null) world.Give("tables.json", Encoding.UTF8.GetBytes(tables));
    }

    /// <summary>What came of it, when it has ended.</summary>
    /// <param name="ended">It came to its end, and was not broken off.</param>
    public static CodeResult Told(Wasi world, bool ended)
    {
        var printed = world.Printed.TrimEnd();
        if (world.PrintedMore) printed += "\n(more was printed, and left out)";
        if (world.Exit is null && !ended) return new((printed.Length == 0 ? "" : printed + "\n") + CodeTool.Broke.Text, Failed: true);
        if (world.Exit is > 0) return new(printed.Length == 0 ? CodeTool.Broke.Text : printed, Failed: true);
        var value = world.Made.FirstOrDefault(f => f.Path == Result) is { Path: not null } file ? Encoding.UTF8.GetString(file.Bytes.Span) : "";
        if (value.Length > MostPrinted) value = value[..MostPrinted] + "...";
        var made = world.Made.Where(f => f.Path != Result && f.Bytes.Length > 0 && !f.Path.StartsWith(Narrow, StringComparison.Ordinal)).OrderBy(f => f.Path, StringComparer.Ordinal).ToList();
        var files = made.Where(f => f.Bytes.Length <= MadeFile.Longest).Take(MadeFile.Most).Select(f => MadeFile.Of(f.Path, f.Bytes.Span) with { Narrow = world.Made.Where(n => n.Path == Narrow + f.Path && n.Bytes.Length <= MadeFile.Longest).Select(n => Encoding.UTF8.GetString(n.Bytes.Span)).FirstOrDefault() }).ToList();
        var told = made.Count > files.Count ? $"({made.Count - files.Count} of its files can't be shown: at most {MadeFile.Most}, each of {MadeFile.Longest / 1000} KB)" : "";
        if (printed.Length == 0) printed = value.Length > 1 ? value[1..] : made.Count > 0 ? "" : "The program ran to its end and printed nothing. Print the result with print().";
        else if (value.Length > 1 && value[0] == '+') printed += $"\n(result) {value[1..]}";
        return new(string.Join("\n", ((string[])[printed, told]).Where(s => s.Length > 0)), Files: files.Count > 0 ? files : null);
    }
}
