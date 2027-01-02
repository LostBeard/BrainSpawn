using System.IO.Compression;
using BrainSpawn.Brain;

namespace BrainSpawn.Server.Tests;

/// <summary>The file with everything of the user. It can come from anybody, and nothing in it may do harm.</summary>
public sealed class BackupTests
{
    static readonly DateTime Made = new(2026, 12, 30, 7, 0, 0, DateTimeKind.Utc);
    static readonly BackupItem Chat = new("chats", new string('a', 32), """{"id":"a","title":"Größe 😀","updated":"2026-12-30T06:00:00Z"}""");

    static async IAsyncEnumerable<BackupItem> Of(params BackupItem[] items) { foreach (var one in items) { await Task.Yield(); yield return one; } }

    static async Task<MemoryStream> WrittenAsync(params BackupItem[] items)
    {
        var file = new MemoryStream();
        await Backup.WriteAsync(file, Made, new Dictionary<string, string> { ["brainspawn.theme"] = "dark" }, Of(items));
        file.Position = 0;
        return file;
    }

    static MemoryStream Zip(params (string Name, string Text)[] files)
    {
        var file = new MemoryStream();
        using (var zip = new ZipArchive(file, ZipArchiveMode.Create, true))
            foreach (var (name, text) in files) { using var entry = new StreamWriter(zip.CreateEntry(name).Open()); entry.Write(text); }
        file.Position = 0;
        return file;
    }

    static string List(int items, string format = "1") => $$"""{"app":"BrainSpawn","format":"{{format}}","made":"2026-12-30T07:00:00.0000000Z","items":"{{items}}"}""";
    static async Task<string> WhyNotAsync(Stream file) => (await Assert.ThrowsAsync<IOException>(() => Backup.ReadAsync(file))).Message;

    [Fact]
    public async Task What_goes_in_comes_out()
    {
        var notes = new BackupItem("memories", "shared", "[]");
        var read = await Backup.ReadAsync(await WrittenAsync(Chat, notes));
        Assert.Equal([Chat, notes], read.Items);
        Assert.Equal(Made, read.Made);
        Assert.Equal("dark", Assert.Single(read.Settings).Value);
    }

    /// <summary>BrainSpawn 0.5.0 reads only format 1, and would call a file with providers a damaged one.</summary>
    [Fact]
    public async Task Only_a_backup_with_providers_needs_a_newer_version()
    {
        async Task<string> FormatAsync(params BackupItem[] items)
        {
            using var zip = new ZipArchive(await WrittenAsync(items));
            using var list = new StreamReader(zip.GetEntry("backup.json")!.Open());
            return System.Text.Json.JsonDocument.Parse(await list.ReadToEndAsync()).RootElement.GetProperty("format").GetString()!;
        }
        var provider = new BackupItem(Backup.Providers, "work", "{}");
        Assert.Equal("1", await FormatAsync(Chat));
        Assert.Equal("2", await FormatAsync(Chat, provider));
        Assert.Equal([Chat, provider], (await Backup.ReadAsync(await WrittenAsync(Chat, provider))).Items);
    }

    [Theory]
    [InlineData("../chats/a.json")]
    [InlineData("chats/../../a.json")]
    [InlineData("chats/..json")]
    [InlineData("chats/A B.json")]
    [InlineData("chats\\a.json")]
    [InlineData("keys/a.json")]
    [InlineData("chats/a.exe")]
    [InlineData("a.json")]
    public async Task A_name_that_does_not_belong_there_is_refused(string name) => Assert.Contains("damaged", await WhyNotAsync(Zip((name, "{}"), ("backup.json", List(1)))));

    [Fact]
    public async Task A_file_that_is_not_whole_or_not_ours_is_refused()
    {
        Assert.Contains("isn't a backup", await WhyNotAsync(new MemoryStream("Hello"u8.ToArray())));
        Assert.Contains("isn't a backup", await WhyNotAsync(Zip(("chats/a.json", "{}"))));
        Assert.Contains("isn't a backup", await WhyNotAsync(Zip(("backup.json", """{"app":"Other","format":"1"}"""))));
        Assert.Contains("newer version", await WhyNotAsync(Zip(("backup.json", List(0, "3")))));
        Assert.Contains("damaged", await WhyNotAsync(Zip(("chats/a.json", "{}"), ("backup.json", List(2))))); // one is missing
        Assert.Contains("damaged", await WhyNotAsync(Zip(("chats/a.json", "{ broken"), ("backup.json", List(1)))));
        Assert.Contains("damaged", await WhyNotAsync(Zip(("chats/a.json", "{}"), ("chats/a.json", "[]"), ("backup.json", List(2))))); // which one counts?
        var whole = (await WrittenAsync(Chat)).ToArray();
        Assert.Contains("damaged", await WhyNotAsync(new MemoryStream(whole[..(whole.Length / 2)])));
    }

    /// <summary>A few kilobytes can become gigabytes.</summary>
    [Fact]
    public async Task A_file_that_grows_without_end_is_stopped()
    {
        var file = new MemoryStream();
        using (var zip = new ZipArchive(file, ZipArchiveMode.Create, true))
        {
            using (var entry = zip.CreateEntry("chats/a.json").Open()) { var nothing = new byte[1 << 20]; for (var i = 0; i < 201; i++) entry.Write(nothing); }
            using var list = new StreamWriter(zip.CreateEntry("backup.json").Open());
            list.Write(List(1));
        }
        file.Position = 0;
        Assert.True(file.Length < 2_000_000);
        Assert.Contains("too large", await WhyNotAsync(file));
    }

    [Fact]
    public async Task What_cannot_be_restored_is_not_written()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => WrittenAsync(new BackupItem("keys", "a", "{}")));
        await Assert.ThrowsAsync<ArgumentException>(() => WrittenAsync(new BackupItem("chats", "../a", "{}")));
    }

    [Theory]
    [InlineData(null, Restoring.Added)]
    [InlineData("""{"id":"a","title":"Größe 😀","updated":"2026-12-30T06:00:00Z"}""", Restoring.Same)]
    [InlineData("""{ "updated": "2026-12-30T06:00:00Z", "id": "a", "title": "Größe 😀" }""", Restoring.Same)]
    [InlineData("""{"id":"a","title":"Old","updated":"2026-12-30T05:59:59Z"}""", Restoring.Renewed)]
    [InlineData("""{"id":"a","title":"New","updated":"2026-12-30T06:00:01Z"}""", Restoring.Kept)]
    [InlineData("""{"id":"a","title":"Another clock","updated":"2026-12-30T08:30:00+02:00"}""", Restoring.Kept)]
    [InlineData("""{"id":"a","title":"Same time","updated":"2026-12-30T06:00:00Z"}""", Restoring.Kept)]
    [InlineData("{ broken", Restoring.Renewed)]
    public void Nothing_newer_is_lost(string? here, Restoring what) => Assert.Equal(what, Backup.Compare(Chat, here));
}
