using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using BrainSpawn.Brain.Python;
using BrainSpawn.Server;

// Makes src/BrainSpawn.Web/wwwroot/python/python-3.14.bin out of the WASI build of Python by Brett Cannon (MIT; Python itself: PSF licence):
//   dotnet run --project tools/PythonPack
// 1. python.wasm without what is only for debugging (30 MB become 8), and with a limit for its memory, so that a program that wants more gets a MemoryError and harms nothing else.
// 2. Python's own library, compiled by this very Python, which then starts in a tenth of the time. What can't work in there stays out.

const string Source = "https://github.com/brettcannon/cpython-wasi-build/releases/download/v3.14.11/python-3.14.11-wasi_sdk-24.zip", Sum = "b14b2a33a64ab8b48cc21ab0fcc87d6164de8b60edb174d75a031ccea5112a81";
const int MostMemory = 384 * 16; // in pages of 64 KB
string[] without = ["test", "idlelib", "tkinter", "ensurepip", "turtledemo", "pydoc_data", "venv", "unittest", "xmlrpc", "wsgiref", "curses", "dbm", "multiprocessing", "concurrent", "asyncio", "ctypes", "sqlite3", "site-packages",
    "lib-dynload", "turtle.py", "pydoc.py", "doctest.py", "_pyrepl", "http", "email"];

var folder = new DirectoryInfo(AppContext.BaseDirectory);
while (!File.Exists(Path.Combine(folder.FullName, "PLANS.md"))) folder = folder.Parent ?? throw new IOException("This has to run inside the repository.");
using var net = new HttpClient();
var zipped = args.Length > 0 ? File.ReadAllBytes(args[0]) : await net.GetByteArrayAsync(Source);
if (Convert.ToHexStringLower(SHA256.HashData(zipped)) != Sum) throw new InvalidDataException("This is not the file that was looked at.");

using var zip = new ZipArchive(new MemoryStream(zipped));
var program = Smaller(Bytes(zip.GetEntry("python.wasm")!));
var library = zip.Entries.Where(e => e.FullName.StartsWith("lib/python3.14/") && e.FullName.EndsWith(".py")).Select(e => (Path: e.FullName["lib/python3.14/".Length..], Bytes: Bytes(e)))
    .Where(f => !without.Contains(f.Path.Split('/')[0])).OrderBy(f => f.Path, StringComparer.Ordinal).ToList();

const string Compile = """
    import marshal, struct, binascii, importlib.util as u
    rows, at, n = [], 0, 0
    with open('/made.zip', 'wb') as out:
        for rel in open('/list.txt').read().split():
            src = open('/src/' + rel, 'rb').read()
            code = compile(src, rel, 'exec', dont_inherit=True, optimize=2)
            data = u.MAGIC_NUMBER + struct.pack('<I', 1) + u.source_hash(src) + marshal.dumps(code)
            name = (rel + 'c').encode(); crc = binascii.crc32(data)
            out.write(struct.pack('<IHHHHHIIIHH', 0x04034b50, 20, 0, 0, 0, 0x21, crc, len(data), len(data), len(name), 0) + name + data)
            rows.append(struct.pack('<IHHHHHHIIIHHHHHII', 0x02014b50, 20, 20, 0, 0, 0, 0x21, crc, len(data), len(data), len(name), 0, 0, 0, 0, 0, at) + name)
            at += 30 + len(name) + len(data); n += 1
        d = b''.join(rows); out.write(d + struct.pack('<IHHHHIIH', 0x06054b50, 0, 0, n, n, len(d), at, 0))
    print(n, 'modules')
    """;
var world = new PythonHost.World(["python", "-I", "-S", "-B", "-X", "utf8", "-c", Compile], 100_000, 100_000_000);
foreach (var (path, bytes) in library) { world.Give("lib/python3.14/" + path, bytes); world.Give("src/" + path, bytes); }
world.Give("lib/python3.14/lib-dynload/.here", []);
world.Give("list.txt", Encoding.UTF8.GetBytes(string.Join('\n', library.Select(f => f.Path))));
using (var host = new PythonHost(new(program, []))) host.Run(world);
Console.WriteLine(world.Printed);
var made = world.Made.FirstOrDefault(f => f.Path == "made.zip");
if (world.Exit is > 0 || made.Path is null) return 1;

var to = Path.Combine(folder.FullName, "src", "BrainSpawn.Web", "wwwroot", "python", PythonPack.File);
Directory.CreateDirectory(Path.GetDirectoryName(to)!);
using (var file = File.Create(to)) new PythonPack(program, made.Bytes.ToArray()).Write(file);
File.WriteAllBytes(Path.Combine(Path.GetDirectoryName(to)!, "LICENSE.txt"), Bytes(zip.GetEntry("LICENSE")!));
Console.WriteLine($"{to}: {new FileInfo(to).Length:N0} bytes (program {program.Length:N0}, library {made.Bytes.Length:N0})");
return 0;

static byte[] Bytes(ZipArchiveEntry entry)
{
    using var from = entry.Open();
    using var to = new MemoryStream();
    from.CopyTo(to);
    return to.ToArray();
}

static byte[] Smaller(byte[] wasm)
{
    using var less = new MemoryStream();
    less.Write(wasm, 0, 8);
    for (var at = 8; at < wasm.Length;)
    {
        var (start, kind) = (at, wasm[at++]);
        var length = Number(wasm, ref at);
        if (kind == 5) // its memory
        {
            var inside = at;
            if (wasm[inside++] != 1 || wasm[inside++] != 0) throw new InvalidDataException("One memory without a limit was expected.");
            byte[] limits = [1, 1, .. Leb(Number(wasm, ref inside)), .. Leb(MostMemory)];
            less.Write([5, .. Leb(limits.Length), .. limits]);
        }
        else if (kind != 0) less.Write(wasm, start, at + length - start); // 0: for debugging
        at += length;
    }
    return less.ToArray();
}

static int Number(byte[] bytes, ref int at)
{
    var (number, shift) = (0, 0);
    byte one;
    do { one = bytes[at++]; number |= (one & 127) << shift; shift += 7; } while ((one & 128) != 0);
    return number;
}

static byte[] Leb(int number)
{
    var bytes = new List<byte>();
    do { var low = (byte)(number & 127); number >>= 7; bytes.Add(number == 0 ? low : (byte)(low | 128)); } while (number != 0);
    return [.. bytes];
}
