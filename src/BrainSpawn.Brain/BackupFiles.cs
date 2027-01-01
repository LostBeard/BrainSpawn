using System.Buffers.Binary;
using System.Text;

namespace BrainSpawn.Brain;

/// <summary>A file in a backup that is not read into memory: where its content stands in the zip.</summary>
/// <param name="At">Where its own header begins. Its content comes behind that (<see cref="BackupFiles.Skip"/>).</param>
public sealed record PackedFile(string Name, long At, long Bytes, uint Crc);

/// <summary>What a backup with files consists of.</summary>
/// <param name="TextEnd">So much of its beginning is the ordinary backup.</param>
/// <param name="End">This behind that beginning makes a whole zip, for <see cref="Backup.ReadAsync"/>.</param>
public sealed record BackupLayout(long TextEnd, byte[] End, List<PackedFile> Files);

/// <summary>
/// Pictures, sound, videos and 3D objects in a backup. They can be larger than the memory of a page, so they are put behind the ordinary backup as they are, without packing: whoever writes it
/// puts it together from pieces, and whoever reads it takes the pieces out. The result is an ordinary zip file that every program can open.
/// </summary>
public sealed class BackupFiles
{
    public const string Folder = "made-files/";

    /// <summary>In bytes, for a whole backup. Larger zip files need a newer form, which this does not write.</summary>
    public const long Largest = 4_000_000_000;
    /// <summary>What has to be read of the end of a file to find its list.</summary>
    public const int Tail = EndSize + ushort.MaxValue;
    public const int HeaderSize = 30;
    const int EndSize = 22, EntrySize = 46, LargestList = 100_000_000, MostFiles = ushort.MaxValue - 1;
    const uint Header = 0x04034b50, Entry = 0x02014b50, EndMark = 0x06054b50;
    const string TooLarge = "This would be more than 4 GB, which is too large for one backup. Save it without what you made, or delete some of it first.", Damaged = "This backup is damaged, so nothing was changed.",
        Repacked = "Another program has packed this backup again. Use the original file.";

    readonly MemoryStream _list = new();
    long _length;
    int _count;

    /// <param name="zip">The ordinary backup, whole.</param>
    public BackupFiles(byte[] zip)
    {
        var end = EndOf(zip, zip.Length);
        (_count, _length) = (end.Count, end.At);
        Start = zip.AsMemory(0, (int)end.At);
        _list.Write(zip, (int)end.At, end.Size);
    }

    /// <summary>The beginning of the new file.</summary>
    public ReadOnlyMemory<byte> Start { get; }

    /// <summary>What comes before the content of the next file.</summary>
    /// <param name="name">Without a folder. Plain letters, digits, '-' and '.' only.</param>
    /// <exception cref="IOException">It is too large. The message is for the user.</exception>
    public byte[] Add(string name, long bytes, uint crc, DateTime at)
    {
        if (!IsName(name)) throw new ArgumentException($"{name} can't be in a backup.");
        var full = Encoding.ASCII.GetBytes(Folder + name);
        if (_length + HeaderSize + full.Length + bytes + _list.Length + EntrySize + full.Length + EndSize > Largest || _count >= MostFiles) throw new IOException(TooLarge);
        var (time, date) = ((ushort)(at.Hour << 11 | at.Minute << 5 | at.Second / 2), (ushort)(Math.Clamp(at.Year - 1980, 0, 127) << 9 | at.Month << 5 | at.Day));
        var header = new byte[HeaderSize + full.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(header, Header);
        Facts(header.AsSpan(4));
        full.CopyTo(header, HeaderSize);
        var entry = new byte[EntrySize + full.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(entry, Entry);
        BinaryPrimitives.WriteUInt16LittleEndian(entry.AsSpan(4), 20);
        Facts(entry.AsSpan(6));
        BinaryPrimitives.WriteUInt32LittleEndian(entry.AsSpan(42), (uint)_length);
        full.CopyTo(entry, EntrySize);
        _list.Write(entry);
        _length += header.Length + bytes;
        _count++;
        return header;

        // The same in both: version 2.0, nothing special, not packed, when, and how much.
        void Facts(Span<byte> to)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(to, 20);
            BinaryPrimitives.WriteUInt16LittleEndian(to[6..], time);
            BinaryPrimitives.WriteUInt16LittleEndian(to[8..], date);
            BinaryPrimitives.WriteUInt32LittleEndian(to[10..], crc);
            BinaryPrimitives.WriteUInt32LittleEndian(to[14..], (uint)bytes);
            BinaryPrimitives.WriteUInt32LittleEndian(to[18..], (uint)bytes);
            BinaryPrimitives.WriteUInt16LittleEndian(to[22..], (ushort)full.Length);
        }
    }

    /// <summary>What comes behind the last file.</summary>
    public byte[] End() => [.. _list.ToArray(), .. Ending(_count, (int)_list.Length, _length)];

    /// <summary>Finds the list of a zip file.</summary>
    /// <param name="tail">Its end: <see cref="Tail"/> bytes, or all of it.</param>
    /// <returns>Where the list begins, and how long it is with all that is behind it.</returns>
    /// <exception cref="IOException">It is no such file. The message is for the user.</exception>
    public static (long At, int Length) ListOf(byte[] tail, long length)
    {
        var end = EndOf(tail, length);
        return (end.At, checked((int)(length - end.At)));
    }

    /// <summary>Takes the files out of the list.</summary>
    /// <param name="list">What <see cref="ListOf"/> has found.</param>
    /// <param name="at">Where it begins.</param>
    public static BackupLayout Read(byte[] list, long at)
    {
        var end = EndOf(list, at + list.Length);
        if (end.At != at) throw new IOException(Damaged);
        var (files, texts, count, textEnd, lastText) = (new List<PackedFile>(), new MemoryStream(), 0, at, 0L);
        var names = new HashSet<string>();
        var from = 0;
        for (var i = 0; i < end.Count; i++)
        {
            if (from + EntrySize > end.Size || BinaryPrimitives.ReadUInt32LittleEndian(list.AsSpan(from)) != Entry) throw new IOException(Damaged);
            var one = list.AsSpan(from);
            int name = BinaryPrimitives.ReadUInt16LittleEndian(one[28..]), size = EntrySize + name + BinaryPrimitives.ReadUInt16LittleEndian(one[30..]) + BinaryPrimitives.ReadUInt16LittleEndian(one[32..]);
            if (from + size > end.Size) throw new IOException(Damaged);
            var full = Encoding.UTF8.GetString(one.Slice(EntrySize, name));
            long place = BinaryPrimitives.ReadUInt32LittleEndian(one[42..]), packed = BinaryPrimitives.ReadUInt32LittleEndian(one[20..]), bytes = BinaryPrimitives.ReadUInt32LittleEndian(one[24..]);
            if (place + HeaderSize + packed > at) throw new IOException(Damaged);
            if (full.StartsWith(Folder, StringComparison.Ordinal))
            {
                if (BinaryPrimitives.ReadUInt16LittleEndian(one[10..]) != 0 || packed != bytes) throw new IOException(Repacked);
                if (!IsName(full[Folder.Length..]) || !names.Add(full)) throw new IOException(Damaged);
                files.Add(new(full[Folder.Length..], place, bytes, BinaryPrimitives.ReadUInt32LittleEndian(one[16..])));
                textEnd = Math.Min(textEnd, place);
            }
            else
            {
                texts.Write(one[..size]);
                lastText = Math.Max(lastText, place);
                count++;
            }
            from += size;
        }
        if (files.Count > 0 && lastText >= textEnd) throw new IOException(Repacked); // the files are not behind all the rest
        return new(textEnd, [.. texts.ToArray(), .. Ending(count, (int)texts.Length, textEnd)], files);
    }

    /// <summary>How much there is before the content of a file.</summary>
    /// <param name="header">The first <see cref="HeaderSize"/> bytes from <see cref="PackedFile.At"/>.</param>
    public static int Skip(ReadOnlySpan<byte> header) => header.Length == HeaderSize && BinaryPrimitives.ReadUInt32LittleEndian(header) == Header
        ? HeaderSize + BinaryPrimitives.ReadUInt16LittleEndian(header[26..]) + BinaryPrimitives.ReadUInt16LittleEndian(header[28..]) : throw new IOException(Damaged);

    static bool IsName(string name) => name.Length is > 0 and < 100 && name[0] != '.' && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.');

    static byte[] Ending(int count, int size, long at)
    {
        var end = new byte[EndSize];
        BinaryPrimitives.WriteUInt32LittleEndian(end, EndMark);
        BinaryPrimitives.WriteUInt16LittleEndian(end.AsSpan(8), (ushort)count);
        BinaryPrimitives.WriteUInt16LittleEndian(end.AsSpan(10), (ushort)count);
        BinaryPrimitives.WriteUInt32LittleEndian(end.AsSpan(12), (uint)size);
        BinaryPrimitives.WriteUInt32LittleEndian(end.AsSpan(16), (uint)at);
        return end;
    }

    static (long At, int Size, int Count) EndOf(byte[] tail, long length)
    {
        for (var i = tail.Length - EndSize; i >= 0; i--)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(i)) != EndMark || i + EndSize + BinaryPrimitives.ReadUInt16LittleEndian(tail.AsSpan(i + 20)) != tail.Length) continue;
            var (count, size, at) = (BinaryPrimitives.ReadUInt16LittleEndian(tail.AsSpan(i + 10)), BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(i + 12)), BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(i + 16)));
            if (count == ushort.MaxValue || at == uint.MaxValue) throw new IOException(TooLarge);
            if (size > LargestList || at + (long)size != length - tail.Length + i) throw new IOException(Damaged);
            return (at, (int)size, count);
        }
        throw new IOException(length < 100 ? "This isn't a backup of BrainSpawn." : Damaged); // as Backup.ReadAsync says it
    }
}

/// <summary>The sum by which a zip file notices that something in it is damaged. Counted piece by piece.</summary>
public struct ZipSum
{
    static readonly uint[][] Tables = Make();
    uint _left;

    public readonly uint Value => _left;

    public void Add(ReadOnlySpan<byte> piece)
    {
        var (sum, t) = (~_left, Tables);
        for (; piece.Length >= 4; piece = piece[4..])
        {
            sum ^= BinaryPrimitives.ReadUInt32LittleEndian(piece);
            sum = t[3][sum & 255] ^ t[2][sum >> 8 & 255] ^ t[1][sum >> 16 & 255] ^ t[0][sum >> 24];
        }
        foreach (var b in piece) sum = t[0][(sum ^ b) & 255] ^ sum >> 8;
        _left = ~sum;
    }

    static uint[][] Make()
    {
        var tables = new uint[4][];
        for (var t = 0; t < 4; t++)
        {
            tables[t] = new uint[256];
            for (uint i = 0; i < 256; i++)
            {
                var sum = t == 0 ? i : tables[t - 1][i];
                if (t == 0) for (var bit = 0; bit < 8; bit++) sum = (sum & 1) != 0 ? 0xEDB88320 ^ sum >> 1 : sum >> 1;
                else sum = tables[0][sum & 255] ^ sum >> 8;
                tables[t][i] = sum;
            }
        }
        return tables;
    }
}
