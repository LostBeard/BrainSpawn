using BrainSpawn.Brain;
using BrainSpawn.Brain.Python;
using Wasmtime;

namespace BrainSpawn.Server;

/// <summary>Runs Python right here, in Wasmtime. What it can reach is what <see cref="Wasi"/> gives it. Time and the stack are watched from outside, as with JavaScript (<see cref="CodeProcess"/>).</summary>
public sealed class PythonHost : IDisposable
{
    readonly Engine _engine;
    readonly Module _module;
    readonly PythonPack _pack;

    /// <param name="python">The file with Python (<see cref="PythonPack"/>).</param>
    /// <param name="kept">The folder for what is made of it for this processor.</param>
    public static PythonHost Open(string python, string kept)
    {
        var own = Path.Combine(kept, $"{Path.GetFileNameWithoutExtension(python)}-{new FileInfo(python).Length}.compiled");
        using var file = File.OpenRead(python);
        return new(PythonPack.ReadAsync(file).GetAwaiter().GetResult(), own); // another Python has another length
    }

    /// <param name="kept">Where the program is kept in the language of this processor, which takes seconds to make. Null: nowhere.</param>
    public PythonHost(PythonPack pack, string? kept = null)
    {
        _pack = pack;
        _engine = new(new Config().WithMaximumStackSize(1_900_000));
        _module = Kept(kept) ?? Make(kept);
    }

    Module? Kept(string? file)
    {
        if (file is null || !File.Exists(file)) return null;
        try { return Module.DeserializeFile(_engine, "python", file); }
        catch (WasmtimeException) { return null; } // of another Wasmtime, or for another processor
    }

    Module Make(string? file)
    {
        var module = Module.FromBytes(_engine, "python", _pack.Program);
        if (file is null) return module;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
            var part = $"{file}.{Environment.ProcessId}";
            File.WriteAllBytes(part, module.Serialize());
            File.Move(part, file, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // the next time it is made again
        return module;
    }

    public CodeResult Run(string code, string? tables)
    {
        var world = new World(PythonProgram.Arguments, PythonProgram.MostPrinted, PythonProgram.MostFiles);
        PythonProgram.Prepare(world, _pack, code, tables);
        return PythonProgram.Told(world, Run(world));
    }

    /// <summary>False: it was broken off, or has ended itself (<see cref="Wasi.Exit"/>).</summary>
    public bool Run(World world)
    {
        using var store = new Store(_engine);
        using var linker = new Linker(_engine);
        foreach (var (name, parameters) in Wasi.Calls)
            linker.DefineFunction("wasi_snapshot_preview1", name, (caller, given, back) =>
            {
                Span<long> numbers = stackalloc long[given.Length];
                for (var i = 0; i < given.Length; i++) numbers[i] = parameters[i] == 'I' ? given[i].AsInt64() : given[i].AsInt32();
                var said = world.Call(name, numbers);
                if (back.Length > 0) back[0] = said;
            }, [.. parameters.Select(p => p == 'I' ? ValueKind.Int64 : ValueKind.Int32)], name == "proc_exit" ? [] : [ValueKind.Int32]);
        var instance = linker.Instantiate(store, _module);
        world.Memory = instance.GetMemory("memory");
        try { instance.GetAction("_start")!(); return true; }
        catch (WasmtimeException) { return false; } // after proc_exit comes an instruction that ends everything
    }

    public void Dispose() { _module.Dispose(); _engine.Dispose(); }

    public sealed class World(IEnumerable<string> arguments, int mostPrinted, long mostFiles) : Wasi(arguments, mostPrinted, mostFiles)
    {
        internal Memory? Memory;
        protected override void Read(uint at, Span<byte> into) => Memory!.GetSpan(at, into.Length).CopyTo(into);
        protected override void Write(uint at, ReadOnlySpan<byte> from) => from.CopyTo(Memory!.GetSpan(at, from.Length));
    }
}
