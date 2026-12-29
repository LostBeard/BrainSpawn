using System.Text;
using BrainSpawn.Brain;
using BrainSpawn.TestTools;

namespace BrainSpawn.Server.Tests;

/// <summary>Another program has one of our files open, as a virus scanner or a backup does. Only Windows minds.</summary>
public sealed class WholeFileTests : IDisposable
{
    readonly string _folder = Directory.CreateTempSubdirectory("brainspawn-test-").FullName;
    public void Dispose() => Directory.Delete(_folder, recursive: true);

    /// <summary>Holds a file open for a second. It can be read meanwhile, and neither replaced nor deleted.</summary>
    static Task HoldAsync(string file)
    {
        var held = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Task.Run(async () => { await Task.Delay(1000); held.Dispose(); });
    }

    [Theory]
    [InlineData("async"), InlineData("sync"), InlineData("move"), InlineData("delete")]
    public async Task A_file_that_is_open_elsewhere_is_replaced_or_deleted_a_moment_later(string way)
    {
        if (!OperatingSystem.IsWindows()) return;
        var file = Path.Combine(_folder, "one.json");
        await File.WriteAllTextAsync(file, "old");
        var holding = HoldAsync(file);
        Assert.ThrowsAny<Exception>(() => File.Delete(file)); // or nothing is held, and this shows nothing
        var words = Encoding.UTF8.GetBytes("new");
        switch (way)
        {
            case "async": await WholeFile.WriteAsync(file, words); break;
            case "sync": WholeFile.Write(file, words); break;
            case "move": await File.WriteAllBytesAsync(file + ".part", words); await WholeFile.MoveAsync(file + ".part", file); break;
            default: await WholeFile.DeleteAsync(file); break;
        }
        if (way == "delete") Assert.False(File.Exists(file)); else Assert.Equal("new", await File.ReadAllTextAsync(file));
        await holding;
        Assert.Equal(way == "delete" ? [] : [file], Directory.GetFiles(_folder)); // nothing half done is left
    }

    [Fact]
    public async Task A_file_that_stays_open_is_left_as_it_was_and_the_failure_is_told()
    {
        if (!OperatingSystem.IsWindows()) return;
        var file = Path.Combine(_folder, "one.json");
        await File.WriteAllTextAsync(file, "old");
        using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.True(await Assert.ThrowsAnyAsync<Exception>(() => WholeFile.WriteAsync(file, "new"u8.ToArray())) is IOException or UnauthorizedAccessException);
        Assert.Equal("old", await File.ReadAllTextAsync(file));
        await Assert.ThrowsAsync<DirectoryNotFoundException>(() => WholeFile.WriteAsync(Path.Combine(_folder, "none", "one.json"), "new"u8.ToArray())); // waiting does not help there
    }

    [Fact]
    public async Task Settings_are_saved_while_their_file_is_open_elsewhere()
    {
        var data = new DataFolder(_folder);
        data.Change(s => s.ModelsFolder = "before");
        var holding = HoldAsync(Path.Combine(_folder, "settings.json"));
        data.Change(s => s.ModelsFolder = "after");
        await holding;
        Assert.Equal("after", new DataFolder(_folder).Settings.ModelsFolder);
    }
}

public sealed partial class HiveTests
{
    /// <summary>If the file stayed, the device would be in the hive again after a restart.</summary>
    [Fact]
    public async Task A_device_leaves_for_good_while_its_file_is_open_elsewhere()
    {
        await using var hub = await LocalHub.StartAsync();
        await using var pc = new Device("The PC", hub);
        await pc.Hive.BeginAsync(pc.Name);
        var file = Path.Combine(pc.Data.Path, "hive.json");
        var held = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        var letGo = Task.Run(async () => { await Task.Delay(1000); held.Dispose(); });
        await pc.Hive.LeaveAsync();
        await letGo;
        await pc.StopAsync();
        pc.Start();
        await pc.Hive.Known;
        Assert.False(pc.Hive.State.In);
    }
}
