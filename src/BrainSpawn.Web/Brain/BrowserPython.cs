using BrainSpawn.Brain;
using BrainSpawn.Brain.Python;
using SpawnDev.SpawnJS;
using SpawnDev.SpawnJS.JSObjects;

namespace BrainSpawn.Web.Brain;

/// <summary>Runs Python right here, in the WebAssembly of the browser. Only to be called in a worker that has nothing else to do (<see cref="CodeWorker"/>).</summary>
public sealed class BrowserPython
{
    readonly SpawnJSRuntime _js = SpawnJSRuntime.Instance;
    readonly PythonPack _pack;
    readonly SpawnJSObjectReference _module;

    BrowserPython(PythonPack pack, SpawnJSObjectReference module) => (_pack, _module) = (pack, module);

    /// <param name="address">Of the file with Python, in full. The browser keeps it after the first time.</param>
    public static async Task<BrowserPython> OpenAsync(string address)
    {
        using var answer = await SpawnJSRuntime.Instance.Fetch(address);
        if (!answer.Ok) throw new IOException($"Python could not be loaded ({answer.Status}). It needs the internet the first time.");
        using var packed = await answer.ArrayBuffer();
        var pack = await PythonPack.ReadAsync(new MemoryStream(packed.ReadBytes()));
        using var program = new Uint8Array(pack.Program);
        return new(pack with { Program = [] }, await SpawnJSRuntime.Instance.CallAsync<Uint8Array, SpawnJSObjectReference>("WebAssembly.compile", program));
    }

    public CodeResult Run(string code, string? tables)
    {
        using var world = new World();
        PythonProgram.Prepare(world, _pack, code, tables);
        using var calls = _js.New<SpawnJSObjectReference>("Object");
        foreach (var (name, parameters) in Wasi.Calls) calls.Set(name, world.Answer(name, parameters));
        using var all = _js.New<SpawnJSObjectReference>("Object");
        all.Set("wasi_snapshot_preview1", calls);
        using var instance = _js.New<SpawnJSObjectReference, SpawnJSObjectReference, SpawnJSObjectReference>("WebAssembly.Instance", _module, all);
        world.Memory = instance.Get<SpawnJSObjectReference>("exports.memory");
        var ended = false;
        try { instance.CallVoid("exports._start"); ended = true; }
        catch (Exception ex) { if (world.Exit is null) Console.WriteLine("[python] " + ex.Message); } // after proc_exit comes an instruction that ends everything
        return PythonProgram.Told(world, ended);
    }

    sealed class World() : Wasi(PythonProgram.Arguments, PythonProgram.MostPrinted, PythonProgram.MostFiles), IDisposable
    {
        public SpawnJSObjectReference? Memory;
        readonly List<Callback> _answers = [];
        Uint8Array? _all;

        /// <summary>The whole memory of the program. When it grows, the browser gives it a new one and the old one is empty.</summary>
        Uint8Array All()
        {
            if (_all is { Length: > 0 } same) return same;
            _all?.Dispose();
            using var buffer = Memory!.Get<ArrayBuffer>("buffer");
            return _all = new(buffer);
        }

        protected override void Read(uint at, Span<byte> into)
        {
            if (into.Length == 0) return;
            var bytes = All().ReadBytes(at, into.Length);
            if (bytes.Length != into.Length) throw new ArgumentOutOfRangeException(nameof(at));
            bytes.CopyTo(into);
        }

        protected override void Write(uint at, ReadOnlySpan<byte> from)
        {
            if (from.Length == 0) return;
            var all = All();
            if (at + (long)from.Length > all.Length) throw new ArgumentOutOfRangeException(nameof(at));
            all.Set(from.ToArray(), at);
        }

        static long Big(BigInt number) { using (number) return (long)number.ToBigInteger(); }

        /// <summary>A function for the browser. Numbers of 64 bits come as BigInt, so each row of parameters needs its own.</summary>
        public Callback Answer(string name, string parameters)
        {
            Callback answer = parameters switch
            {
                "" => new FuncCallback<int>(() => Call(name, [])),
                "i" => new FuncCallback<int, int>(a => Call(name, [a])),
                "iI" => new FuncCallback<int, BigInt, int>((a, b) => Call(name, [a, Big(b)])),
                "ii" => new FuncCallback<int, int, int>((a, b) => Call(name, [a, b])),
                "iii" => new FuncCallback<int, int, int, int>((a, b, c) => Call(name, [a, b, c])),
                "iIi" => new FuncCallback<int, BigInt, int, int>((a, b, c) => Call(name, [a, Big(b), c])),
                "iiii" => new FuncCallback<int, int, int, int, int>((a, b, c, d) => Call(name, [a, b, c, d])),
                "iIii" => new FuncCallback<int, BigInt, int, int, int>((a, b, c, d) => Call(name, [a, Big(b), c, d])),
                "iIIi" => new FuncCallback<int, BigInt, BigInt, int, int>((a, b, c, d) => Call(name, [a, Big(b), Big(c), d])),
                "iiiii" => new FuncCallback<int, int, int, int, int, int>((a, b, c, d, e) => Call(name, [a, b, c, d, e])),
                "iiiIi" => new FuncCallback<int, int, int, BigInt, int, int>((a, b, c, d, e) => Call(name, [a, b, c, Big(d), e])),
                "iiiiii" => new FuncCallback<int, int, int, int, int, int, int>((a, b, c, d, e, f) => Call(name, [a, b, c, d, e, f])),
                "iiiiiii" => new FuncCallback<int, int, int, int, int, int, int, int>((a, b, c, d, e, f, g) => Call(name, [a, b, c, d, e, f, g])),
                "iiiiIIi" => new FuncCallback<int, int, int, int, BigInt, BigInt, int, int>((a, b, c, d, e, f, g) => Call(name, [a, b, c, d, Big(e), Big(f), g])),
                "iiiiiIIii" => new FuncCallback<int, int, int, int, int, BigInt, BigInt, int, int, int>((a, b, c, d, e, f, g, h, i) => Call(name, [a, b, c, d, e, Big(f), Big(g), h, i])),
                _ => throw new NotSupportedException(parameters),
            };
            _answers.Add(answer);
            return answer;
        }

        public void Dispose()
        {
            foreach (var answer in _answers) answer.Dispose();
            _all?.Dispose();
            Memory?.Dispose();
        }
    }
}
