using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace BrainSpawn.Brain.Python;

/// <summary>
/// What a WebAssembly program of the kind "WASI preview 1" can ask of the world outside, and all of it happens in memory: its files are the ones it was given and the ones it makes, and they are gone with it.
/// There is no disk, no network and no other program behind these calls, so there is nothing to get out to. Who runs the program (a browser, Wasmtime) hands over its memory and each call.
/// </summary>
public abstract class Wasi
{
    /// <summary>Every call with its parameters: i for 32 bits, I for 64. Each returns an error number, apart from proc_exit.</summary>
    public static readonly IReadOnlyDictionary<string, string> Calls = new Dictionary<string, string>
    {
        ["args_get"] = "ii", ["args_sizes_get"] = "ii", ["environ_get"] = "ii", ["environ_sizes_get"] = "ii", ["clock_res_get"] = "ii", ["clock_time_get"] = "iIi",
        ["fd_advise"] = "iIIi", ["fd_close"] = "i", ["fd_datasync"] = "i", ["fd_fdstat_get"] = "ii", ["fd_fdstat_set_flags"] = "ii", ["fd_filestat_get"] = "ii", ["fd_filestat_set_size"] = "iI",
        ["fd_filestat_set_times"] = "iIIi", ["fd_pread"] = "iiiIi", ["fd_prestat_get"] = "ii", ["fd_prestat_dir_name"] = "iii", ["fd_pwrite"] = "iiiIi", ["fd_read"] = "iiii", ["fd_readdir"] = "iiiIi",
        ["fd_seek"] = "iIii", ["fd_sync"] = "i", ["fd_tell"] = "ii", ["fd_write"] = "iiii", ["path_create_directory"] = "iii", ["path_filestat_get"] = "iiiii", ["path_filestat_set_times"] = "iiiiIIi",
        ["path_link"] = "iiiiiii", ["path_open"] = "iiiiiIIii", ["path_readlink"] = "iiiiii", ["path_remove_directory"] = "iii", ["path_rename"] = "iiiiii", ["path_symlink"] = "iiiii",
        ["path_unlink_file"] = "iii", ["poll_oneoff"] = "iiii", ["proc_exit"] = "i", ["sched_yield"] = "", ["random_get"] = "ii", ["sock_accept"] = "iii", ["sock_recv"] = "iiiiii", ["sock_send"] = "iiiii", ["sock_shutdown"] = "ii",
    };

    const int Fine = 0, BadFile = 8, Exists = 20, Fault = 21, Invalid = 28, IsFolder = 31, Missing = 44, NoSpace = 51, NotThere = 52, NoFolder = 54, NotEmpty = 55, NoSeek = 70;
    const byte Terminal = 2, Folder = 3, Plain = 4;
    const int Root = 3; // the one folder that is open from the start

    sealed class Entry(bool folder, int number)
    {
        public readonly bool IsFolder = folder;
        public readonly int Number = number;
        public byte[] Bytes = [];
        public int Length;
    }

    sealed class Open(Entry entry, string path, bool append)
    {
        public readonly Entry Entry = entry;
        public readonly string Path = path;
        public bool Append = append;
        public long At;
    }

    readonly Dictionary<string, Entry> _entries = new() { [""] = new(true, 1) };
    readonly Dictionary<int, Open> _open = [];
    readonly byte[][] _arguments;
    readonly MemoryStream _printed = new();
    readonly long _mostPrinted, _mostFiles;
    long _slept, _made;
    int _numbers = 1, _next = Root + 1;

    /// <param name="arguments">The first is the name of the program.</param>
    /// <param name="mostPrinted">In bytes. What goes beyond it is counted as printed and dropped.</param>
    /// <param name="mostFiles">What all files that it makes may have, in bytes.</param>
    protected Wasi(IEnumerable<string> arguments, int mostPrinted, long mostFiles)
    {
        _arguments = [.. arguments.Select(a => Encoding.UTF8.GetBytes(a + "\0"))];
        (_mostPrinted, _mostFiles) = (mostPrinted, mostFiles);
        _open[Root] = new(_entries[""], "", false);
    }

    protected abstract void Read(uint at, Span<byte> into);
    protected abstract void Write(uint at, ReadOnlySpan<byte> from);

    /// <summary>What it has said when it ended by itself. Null: it still runs, or came to its end without a word.</summary>
    public int? Exit { get; private set; }

    /// <summary>What it has printed, errors as well, in the order in which it came.</summary>
    public string Printed => Encoding.UTF8.GetString(_printed.GetBuffer(), 0, (int)_printed.Length);

    /// <summary>More was printed than is kept.</summary>
    public bool PrintedMore { get; private set; }

    /// <summary>Puts a file in front of the program. The bytes are not copied; they are when the program writes to it.</summary>
    /// <param name="path">Without a slash in front.</param>
    public void Give(string path, byte[] bytes)
    {
        for (var slash = path.IndexOf('/'); slash > 0; slash = path.IndexOf('/', slash + 1)) _entries.TryAdd(path[..slash], new(true, ++_numbers));
        _entries[path] = new(false, ++_numbers) { Bytes = bytes, Length = bytes.Length };
        _given.Add(_entries[path]);
    }

    readonly HashSet<Entry> _given = [];

    /// <summary>The files that it has made or changed.</summary>
    public IEnumerable<(string Path, ReadOnlyMemory<byte> Bytes)> Made => _entries.Where(e => !e.Value.IsFolder && !_given.Contains(e.Value)).Select(e => (e.Key, (ReadOnlyMemory<byte>)e.Value.Bytes.AsMemory(0, e.Value.Length)));

    /// <summary>Does one call. It never throws: whatever the program hands over is its own fault and its own error number.</summary>
    public int Call(string name, ReadOnlySpan<long> a)
    {
        try
        {
            return name switch
            {
                "args_sizes_get" => Number((uint)a[0], _arguments.Length, (uint)a[1], _arguments.Sum(x => x.Length)),
                "args_get" => Arguments((uint)a[0], (uint)a[1]),
                "environ_sizes_get" => Number((uint)a[0], 0, (uint)a[1], 0),
                "environ_get" or "sched_yield" => Fine,
                "clock_res_get" => Long((uint)a[1], 1_000),
                "clock_time_get" => Long((uint)a[2], Now),
                "random_get" => Random((uint)a[0], (uint)a[1]),
                "poll_oneoff" => Sleep((uint)a[0], (uint)a[1], (int)a[2], (uint)a[3]),
                "proc_exit" => (Exit = (int)a[0]).Value,
                "fd_prestat_get" => a[0] == Root ? Number((uint)a[1], 0, (uint)a[1] + 4, 1) : BadFile,
                "fd_prestat_dir_name" => a[0] == Root ? Bytes((uint)a[1], "/"u8) : BadFile,
                "fd_fdstat_get" => Kind((int)a[0], (uint)a[1]),
                "fd_filestat_get" => a[0] < Root ? About(null, (uint)a[1]) : Opened(a[0]) is { } file ? About(file.Entry, (uint)a[1]) : BadFile,
                "fd_fdstat_set_flags" => Opened(a[0]) is { } file ? Flags(file, (int)a[1]) : BadFile,
                "fd_advise" or "fd_datasync" or "fd_sync" or "fd_filestat_set_times" => a[0] < Root || Opened(a[0]) is not null ? Fine : BadFile,
                "fd_close" => a[0] < Root || _open.Remove((int)a[0]) ? Fine : BadFile,
                "fd_tell" => a[0] < Root ? NoSeek : Opened(a[0]) is { } file ? Long((uint)a[1], file.At) : BadFile,
                "fd_seek" => a[0] < Root ? NoSeek : Opened(a[0]) is { } file ? Seek(file, a[1], (int)a[2], (uint)a[3]) : BadFile,
                "fd_read" => a[0] == 0 ? Number((uint)a[3], 0) : Opened(a[0]) is { } file ? ReadFile(file, null, (uint)a[1], (int)a[2], (uint)a[3]) : BadFile,
                "fd_pread" => Opened(a[0]) is { } file ? ReadFile(file, a[3], (uint)a[1], (int)a[2], (uint)a[4]) : BadFile,
                "fd_write" => a[0] is 1 or 2 ? Print((uint)a[1], (int)a[2], (uint)a[3]) : Opened(a[0]) is { } file ? WriteFile(file, null, (uint)a[1], (int)a[2], (uint)a[3]) : BadFile,
                "fd_pwrite" => Opened(a[0]) is { } file ? WriteFile(file, a[3], (uint)a[1], (int)a[2], (uint)a[4]) : BadFile,
                "fd_filestat_set_size" => Opened(a[0]) is { Entry.IsFolder: false } file ? Size(file.Entry, a[1]) : BadFile,
                "fd_readdir" => Opened(a[0]) is { } file ? List(file, (uint)a[1], (uint)a[2], a[3], (uint)a[4]) : BadFile,
                "path_open" => Path(a[0], a[2], a[3]) is { } path ? OpenAt(path, (int)a[4], (int)a[7], (uint)a[8]) : BadFile,
                "path_filestat_get" => Path(a[0], a[2], a[3]) is not { } path ? BadFile : _entries.TryGetValue(path, out var entry) ? About(entry, (uint)a[4]) : Missing,
                "path_filestat_set_times" => Path(a[0], a[2], a[3]) is not { } path ? BadFile : _entries.ContainsKey(path) ? Fine : Missing,
                "path_create_directory" => Path(a[0], a[1], a[2]) is { } path ? Make(path) : BadFile,
                "path_remove_directory" => Path(a[0], a[1], a[2]) is { } path ? Remove(path, true) : BadFile,
                "path_unlink_file" => Path(a[0], a[1], a[2]) is { } path ? Remove(path, false) : BadFile,
                "path_rename" => Path(a[0], a[1], a[2]) is { } path && Path(a[3], a[4], a[5]) is { } to ? Rename(path, to) : BadFile,
                "path_readlink" => Invalid, // there are no links
                _ => NotThere, // links and sockets
            };
        }
        catch (Exception ex) when (ex is ArgumentException or IndexOutOfRangeException or OverflowException or OutOfMemoryException) { return ex is OutOfMemoryException ? NoSpace : Fault; }
    }

    /// <summary>It goes on while the program sleeps, which takes no time here.</summary>
    long Now => (DateTime.UtcNow - DateTime.UnixEpoch).Ticks * 100 + _slept;

    Open? Opened(long file) => _open.GetValueOrDefault((int)file);

    int Bytes(uint at, ReadOnlySpan<byte> bytes) { Write(at, bytes); return Fine; }

    int Number(uint at, int number)
    {
        Span<byte> four = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(four, number);
        return Bytes(at, four);
    }

    int Number(uint at, int number, uint also, int another) { Number(at, number); return Number(also, another); }

    int Long(uint at, long number)
    {
        Span<byte> eight = stackalloc byte[8];
        BinaryPrimitives.WriteInt64LittleEndian(eight, number);
        return Bytes(at, eight);
    }

    int Arguments(uint list, uint texts)
    {
        foreach (var argument in _arguments)
        {
            Number(list, (int)texts);
            Write(texts, argument);
            (list, texts) = (list + 4, texts + (uint)argument.Length);
        }
        return Fine;
    }

    int Random(uint at, uint count)
    {
        for (var some = new byte[Math.Min(count, 65536)]; count > 0;)
        {
            var now = some.AsSpan(0, (int)Math.Min(count, (uint)some.Length));
            RandomNumberGenerator.Fill(now);
            Write(at, now);
            (at, count) = (at + (uint)now.Length, count - (uint)now.Length);
        }
        return Fine;
    }

    /// <summary>A program that waits for a time has it at once, and the clock says so. One that waits for a file has that too.</summary>
    int Sleep(uint asked, uint told, int count, uint howMany)
    {
        if (count is <= 0 or > 1024) return Invalid;
        var wishes = new byte[48 * count];
        Read(asked, wishes);
        var files = Enumerable.Range(0, count).Any(i => wishes[48 * i + 8] != 0);
        var shortest = long.MaxValue;
        for (var i = 0; i < count; i++)
        {
            var wish = wishes.AsSpan(48 * i, 48);
            if (wish[8] != 0) continue;
            var time = BinaryPrimitives.ReadInt64LittleEndian(wish[24..]);
            shortest = Math.Min(shortest, Math.Max(0, (wish[40] & 1) != 0 ? time - Now : time));
        }
        if (!files) _slept += Math.Min(shortest, long.MaxValue / 4 - _slept);
        var happened = 0;
        Span<byte> one = stackalloc byte[32];
        for (var i = 0; i < count; i++)
        {
            var wish = wishes.AsSpan(48 * i, 48);
            if (files == (wish[8] == 0)) continue;
            one.Clear();
            wish[..8].CopyTo(one);
            one[10] = wish[8];
            Write(told + 32 * (uint)happened++, one);
        }
        return Number(howMany, happened);
    }

    int Kind(int file, uint at)
    {
        var open = Opened(file);
        if (file >= Root && open is null) return BadFile;
        Span<byte> about = stackalloc byte[24];
        about.Clear();
        about[0] = open is null ? Terminal : open.Entry.IsFolder ? Folder : Plain;
        about[2] = open is { Append: true } ? (byte)1 : (byte)0;
        BinaryPrimitives.WriteInt64LittleEndian(about[8..], open is null ? 0b1000000 | 2 : 0x1FFFFFFF); // a terminal can be read and written, and nothing else
        BinaryPrimitives.WriteInt64LittleEndian(about[16..], 0x1FFFFFFF);
        return Bytes(at, about);
    }

    static int Flags(Open file, int flags) { file.Append = (flags & 1) != 0; return Fine; }

    int About(Entry? entry, uint at)
    {
        Span<byte> about = stackalloc byte[64];
        about.Clear();
        BinaryPrimitives.WriteInt64LittleEndian(about, 1);
        BinaryPrimitives.WriteInt64LittleEndian(about[8..], entry?.Number ?? 0);
        about[16] = entry is null ? Terminal : entry.IsFolder ? Folder : Plain;
        BinaryPrimitives.WriteInt64LittleEndian(about[24..], 1);
        BinaryPrimitives.WriteInt64LittleEndian(about[32..], entry?.Length ?? 0);
        return Bytes(at, about); // all its times are 0: nobody asks when a file in memory was made
    }

    int Seek(Open file, long by, int from, uint at)
    {
        var to = by + from switch { 0 => 0, 1 => file.At, 2 => file.Entry.Length, _ => long.MinValue / 2 };
        if (to < 0) return Invalid;
        file.At = to;
        return Long(at, to);
    }

    (uint At, uint Length)[] Parts(uint at, int count)
    {
        if (count is < 0 or > 1024) throw new ArgumentOutOfRangeException(nameof(count));
        var bytes = new byte[8 * count];
        Read(at, bytes);
        return [.. Enumerable.Range(0, count).Select(i => (BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(8 * i)), BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(8 * i + 4))))];
    }

    int ReadFile(Open file, long? place, uint parts, int count, uint howMany)
    {
        if (file.Entry.IsFolder) return IsFolder;
        var (at, all) = (place ?? file.At, 0);
        if (at < 0) return Invalid;
        foreach (var (to, length) in Parts(parts, count))
        {
            var now = (int)Math.Min(length, Math.Max(0, file.Entry.Length - at));
            if (now == 0) continue;
            Write(to, file.Entry.Bytes.AsSpan((int)at, now));
            (at, all) = (at + now, all + now);
        }
        if (place is null) file.At = at;
        return Number(howMany, all);
    }

    int WriteFile(Open file, long? place, uint parts, int count, uint howMany)
    {
        if (file.Entry.IsFolder) return IsFolder;
        var (at, all) = (place ?? (file.Append ? file.Entry.Length : file.At), 0);
        if (at < 0) return Invalid;
        foreach (var (from, length) in Parts(parts, count))
        {
            if (length == 0) continue;
            if (Math.Max(at + length, file.Entry.Length) is var size && Size(file.Entry, size) is not Fine and var wrong) return wrong;
            Read(from, file.Entry.Bytes.AsSpan((int)at, (int)length));
            (at, all) = (at + length, all + (int)length);
        }
        if (place is null) file.At = at;
        return Number(howMany, all);
    }

    /// <summary>Makes it as long as that, and its own if it was given.</summary>
    int Size(Entry entry, long length)
    {
        if (length < 0) return Invalid;
        var own = !_given.Contains(entry);
        if (_made - (own ? entry.Length : 0) + length > _mostFiles) return NoSpace;
        if (!own || length > entry.Bytes.Length)
        {
            var more = new byte[Math.Max(length, Math.Min(2L * entry.Length, _mostFiles))];
            entry.Bytes.AsSpan(0, (int)Math.Min(entry.Length, length)).CopyTo(more);
            entry.Bytes = more;
            _given.Remove(entry);
        }
        else if (length < entry.Length) entry.Bytes.AsSpan((int)length, entry.Length - (int)length).Clear();
        _made += length - (own ? entry.Length : 0);
        entry.Length = (int)length;
        return Fine;
    }

    int Print(uint parts, int count, uint howMany)
    {
        var all = 0;
        foreach (var (from, length) in Parts(parts, count))
        {
            all += (int)length;
            var kept = (int)Math.Min(length, _mostPrinted - _printed.Length);
            PrintedMore |= kept < length;
            if (kept == 0) continue;
            var bytes = new byte[kept];
            Read(from, bytes);
            _printed.Write(bytes);
        }
        return Number(howMany, all);
    }

    /// <summary>Where a path leads, seen from an open folder. Nothing is above the first one.</summary>
    string? Path(long folder, long at, long length)
    {
        if (Opened(folder) is not { Entry.IsFolder: true } from) return null;
        if (length is < 0 or > 4096) throw new ArgumentOutOfRangeException(nameof(length));
        var bytes = new byte[length];
        Read((uint)at, bytes);
        var parts = new List<string>(from.Path.Split('/', StringSplitOptions.RemoveEmptyEntries));
        foreach (var part in Encoding.UTF8.GetString(bytes).Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == "..") { if (parts.Count > 0) parts.RemoveAt(parts.Count - 1); }
            else if (part != ".") parts.Add(part);
        }
        return string.Join('/', parts);
    }

    /// <summary>Null: it can be made there.</summary>
    int? Above(string path) => path.LastIndexOf('/') is > 0 and var slash ? _entries.TryGetValue(path[..slash], out var folder) ? folder.IsFolder ? null : NoFolder : Missing : null;

    int OpenAt(string path, int how, int flags, uint at)
    {
        const int create = 1, folder = 2, only = 4, empty = 8;
        if (_open.Count > 1000) return NoSpace;
        if (_entries.TryGetValue(path, out var entry))
        {
            if ((how & (create | only)) == (create | only)) return Exists;
            if ((how & folder) != 0 && !entry.IsFolder) return NoFolder;
            if (entry.IsFolder && (how & empty) != 0) return IsFolder;
            if ((how & empty) != 0 && Size(entry, 0) is not Fine and var wrong) return wrong;
        }
        else
        {
            if ((how & create) == 0) return Missing;
            if (Above(path) is { } why) return why;
            if (_entries.Count > 10_000) return NoSpace;
            _entries[path] = entry = new(false, ++_numbers);
        }
        _open[_next] = new(entry, path, (flags & 1) != 0);
        return Number(at, _next++);
    }

    int Make(string path)
    {
        if (_entries.ContainsKey(path)) return Exists;
        if (Above(path) is { } why) return why;
        if (_entries.Count > 10_000) return NoSpace;
        _entries[path] = new(true, ++_numbers);
        return Fine;
    }

    IEnumerable<string> Within(string folder) => _entries.Keys.Where(k => k.Length > 0 && (folder.Length == 0 || k.StartsWith(folder + "/", StringComparison.Ordinal)));

    int Remove(string path, bool folder)
    {
        if (!_entries.TryGetValue(path, out var entry)) return Missing;
        if (entry.IsFolder != folder) return folder ? NoFolder : IsFolder;
        if (path.Length == 0) return Invalid;
        if (folder && Within(path).Any()) return NotEmpty;
        if (!folder && !_given.Contains(entry)) _made -= entry.Length;
        _entries.Remove(path);
        return Fine;
    }

    int Rename(string path, string to)
    {
        if (!_entries.TryGetValue(path, out var entry)) return Missing;
        if (path == to) return Fine;
        if (path.Length == 0 || (to + "/").StartsWith(path + "/", StringComparison.Ordinal)) return Invalid;
        if (Above(to) is { } why) return why;
        if (_entries.TryGetValue(to, out var there) && Remove(to, there.IsFolder) is not Fine and var wrong) return wrong;
        foreach (var inside in Within(path).ToList()) { _entries[to + inside[path.Length..]] = _entries[inside]; _entries.Remove(inside); }
        _entries.Remove(path);
        _entries[to] = entry;
        return Fine;
    }

    int List(Open folder, uint at, uint space, long from, uint howMany)
    {
        if (!folder.Entry.IsFolder) return NoFolder;
        var start = folder.Path.Length == 0 ? 0 : folder.Path.Length + 1;
        var names = Within(folder.Path).Where(k => k.IndexOf('/', start) < 0).Order(StringComparer.Ordinal).ToList();
        using var all = new MemoryStream();
        Span<byte> head = stackalloc byte[24];
        for (var i = (int)Math.Clamp(from, 0, names.Count); i < names.Count && all.Length < space; i++)
        {
            var (name, entry) = (Encoding.UTF8.GetBytes(names[i][start..]), _entries[names[i]]);
            head.Clear();
            BinaryPrimitives.WriteInt64LittleEndian(head, i + 1);
            BinaryPrimitives.WriteInt64LittleEndian(head[8..], entry.Number);
            BinaryPrimitives.WriteInt32LittleEndian(head[16..], name.Length);
            head[20] = entry.IsFolder ? Folder : Plain;
            all.Write(head);
            all.Write(name);
        }
        var told = (int)Math.Min(all.Length, space); // the last one may be cut: that says that there are more
        Write(at, all.GetBuffer().AsSpan(0, told));
        return Number(howMany, told);
    }
}
