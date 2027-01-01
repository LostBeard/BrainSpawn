using System.IO.Compression;
using System.Text;
using BrainSpawn.Brain;

namespace BrainSpawn.Server.Tests;

/// <summary>Large files behind an ordinary backup, without ever having them in memory.</summary>
public sealed class BackupFilesTests
{
    static readonly DateTime Made = new(2026, 12, 31, 20, 15, 42, DateTimeKind.Utc);
    static readonly byte[] Picture = [.. Enumerable.Range(0, 70_001).Select(i => (byte)(i * 7 + i / 300))], Sound = Encoding.ASCII.GetBytes("RIFF, and PK\u0005\u0006 in the middle of it");

    static async IAsyncEnumerable<BackupItem> Items()
    {
        yield return new("chats", "a1", """{"id":"a1","title":"Hello"}""");
        await Task.Yield();
        yield return new("made", "b2", """{"id":"b2"}""");
    }

    static async Task<byte[]> TextsAsync()
    {
        using var file = new MemoryStream();
        await Backup.WriteAsync(file, Made, new Dictionary<string, string> { ["brainspawn.theme"] = "dark" }, Items());
        return file.ToArray();
    }

    static uint SumOf(ReadOnlySpan<byte> all, int piece = 1000)
    {
        var sum = new ZipSum();
        for (; all.Length > 0; all = all[Math.Min(piece, all.Length)..]) sum.Add(all[..Math.Min(piece, all.Length)]);
        return sum.Value;
    }

    static async Task<byte[]> WholeAsync()
    {
        var files = new BackupFiles(await TextsAsync());
        using var all = new MemoryStream();
        all.Write(files.Start.Span);
        foreach (var (name, what) in new[] { ("b2.png", Picture), ("c3.wav", Sound), ("empty.glb", []) })
        {
            all.Write(files.Add(name, what.Length, SumOf(what), Made));
            all.Write(what);
        }
        all.Write(files.End());
        return all.ToArray();
    }

    static BackupLayout Read(byte[] file)
    {
        var (at, length) = BackupFiles.ListOf(file[^Math.Min(file.Length, BackupFiles.Tail)..], file.Length);
        return BackupFiles.Read(file.AsSpan((int)at, length).ToArray(), at);
    }

    static byte[] ContentOf(byte[] file, PackedFile one) => file.AsSpan((int)one.At + BackupFiles.Skip(file.AsSpan((int)one.At, BackupFiles.HeaderSize)), (int)one.Bytes).ToArray();

    /// <summary>.NET's own reader checks the sums and the sizes.</summary>
    [Fact]
    public async Task Any_program_can_open_it()
    {
        using var zip = new ZipArchive(new MemoryStream(await WholeAsync()), ZipArchiveMode.Read);
        Assert.Equal(["backup.json", "chats/a1.json", "made-files/b2.png", "made-files/c3.wav", "made-files/empty.glb", "made/b2.json"], zip.Entries.Select(e => e.FullName).Order(StringComparer.Ordinal));
        foreach (var (name, what) in new[] { ("b2.png", Picture), ("c3.wav", Sound), ("empty.glb", []) })
        {
            var entry = zip.GetEntry("made-files/" + name)!;
            using var copy = new MemoryStream();
            await using (var content = entry.Open()) await content.CopyToAsync(copy);
            Assert.Equal(what, copy.ToArray());
            Assert.Equal(SumOf(what), entry.Crc32);
            Assert.Equal(new DateTime(2026, 12, 31, 20, 15, 42), entry.LastWriteTime.DateTime);
        }
    }

    [Fact]
    public async Task It_comes_apart_into_the_ordinary_backup_and_the_files()
    {
        var whole = await WholeAsync();
        var layout = Read(whole);
        var backup = await Backup.ReadAsync(new MemoryStream([.. whole[..(int)layout.TextEnd], .. layout.End]));
        Assert.Equal(["chats/a1", "made/b2"], backup.Items.Select(i => $"{i.Kind}/{i.Id}"));
        Assert.Equal("dark", backup.Settings["brainspawn.theme"]);
        Assert.Equal([("b2.png", SumOf(Picture)), ("c3.wav", SumOf(Sound)), ("empty.glb", 0u)], layout.Files.Select(f => (f.Name, f.Crc)));
        Assert.Equal(Picture, ContentOf(whole, layout.Files[0]));
        Assert.Equal(Sound, ContentOf(whole, layout.Files[1]));
    }

    [Fact]
    public async Task A_backup_without_files_is_read_the_same_way()
    {
        var texts = await TextsAsync();
        var layout = Read(texts);
        Assert.Empty(layout.Files);
        Assert.Equal(2, (await Backup.ReadAsync(new MemoryStream([.. texts[..(int)layout.TextEnd], .. layout.End]))).Items.Count);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(4096)]
    public void The_sum_is_that_of_zip_however_it_is_cut(int piece)
    {
        Assert.Equal(0xCBF43926u, SumOf("123456789"u8, piece)); // the known answer for these digits
        Assert.Equal(SumOf(Picture, Picture.Length), SumOf(Picture, piece));
    }

    [Theory]
    [InlineData("../b2.png")]
    [InlineData("a/b2.png")]
    [InlineData(".png")]
    [InlineData("")]
    public async Task No_name_leads_out_of_the_folder(string name)
    {
        var files = new BackupFiles(await TextsAsync());
        Assert.Throws<ArgumentException>(() => files.Add(name, 1, 0, Made));
    }

    [Fact]
    public async Task More_than_a_zip_file_can_hold_is_said_before_it_is_written()
    {
        var files = new BackupFiles(await TextsAsync());
        files.Add("b2.mp4", 3_000_000_000, 0, Made);
        Assert.Contains("more than 4 GB", Assert.Throws<IOException>(() => files.Add("c3.mp4", 1_100_000_000, 0, Made)).Message);
    }

    /// <summary>A file can come from anybody: whatever is changed in its list, it is refused or read, and nothing else happens.</summary>
    [Fact]
    public async Task A_damaged_list_is_refused_with_a_sentence()
    {
        var whole = await WholeAsync();
        Assert.Throws<IOException>(() => Read(whole[..^5]));
        Assert.Throws<IOException>(() => Read(whole[10..]));
        Assert.Throws<IOException>(() => Read(new byte[500]));
        var (at, _) = BackupFiles.ListOf(whole, whole.Length);
        for (var i = (int)at; i < whole.Length; i++)
        {
            var wrong = whole.ToArray();
            wrong[i] ^= 0xFF;
            try { foreach (var file in Read(wrong).Files) { Assert.True(file.At + BackupFiles.HeaderSize + file.Bytes <= at); Assert.DoesNotContain('/', file.Name); } }
            catch (IOException) { }
        }
    }

    [Fact]
    public async Task One_that_another_program_has_packed_again_is_refused()
    {
        using var copy = new MemoryStream();
        using (var from = new ZipArchive(new MemoryStream(await WholeAsync()), ZipArchiveMode.Read))
        using (var to = new ZipArchive(copy, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var one in from.Entries)
            {
                await using var read = one.Open();
                await using var write = to.CreateEntry(one.FullName, CompressionLevel.Optimal).Open();
                await read.CopyToAsync(write);
            }
        Assert.Contains("packed this backup again", Assert.Throws<IOException>(() => Read(copy.ToArray())).Message);
    }
}
