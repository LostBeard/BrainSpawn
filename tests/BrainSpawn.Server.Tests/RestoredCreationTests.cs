using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BrainSpawn.Brain;

namespace BrainSpawn.Server.Tests;

/// <summary>What a backup brings comes into the library of the desktop app the way the page sends it.</summary>
public sealed class RestoredCreationTests
{
    static readonly string? Device = Environment.GetEnvironmentVariable("BRAINSPAWN_DEVICE") is { Length: > 0 } name ? name : null;
    static readonly byte[] File = [.. Enumerable.Range(0, 3_000_000).Select(i => (byte)(i * 13 + (i >> 8)))];
    static readonly Creation Fox = Creation.Bring("fox.png", 64, 64) with { Bytes = File.Length, FileName = "An old name.png", At = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero) };

    static ByteArrayContent Body(Creation what, byte[] file, int? length = null)
    {
        var about = JsonSerializer.SerializeToUtf8Bytes(what, BrainJson.Default.Creation);
        var first = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(first, length ?? about.Length);
        return new([.. first, .. about, .. file]);
    }

    static async Task<HttpClient> WindowAsync(ServerRig rig)
    {
        var window = await rig.WindowAsync();
        window.DefaultRequestHeaders.Add("Origin", window.BaseAddress!.GetLeftPart(UriPartial.Authority));
        return window;
    }

    static async Task<WorkshopState> LookAsync(HttpClient window) => (await window.GetFromJsonAsync("/brain/made", BrainJson.Default.WorkshopState))!;

    [Fact]
    public async Task It_is_there_as_it_was_and_only_once()
    {
        await using var rig = await ServerRig.StartAsync(Device);
        using var window = await WindowAsync(rig);
        for (var i = 0; i < 2; i++)
        {
            using var taken = await window.PostAsync("/brain/made/restored", Body(Fox with { On = new('a', 64) }, File));
            Assert.Equal(HttpStatusCode.NoContent, taken.StatusCode);
        }
        var here = Assert.Single((await LookAsync(window)).Made);
        Assert.Equal(Fox with { FileName = Fox.NameOfFile() }, here); // its words and its time, a name of its own, and no device
        Assert.Equal(File, await window.GetByteArrayAsync("/brain/made/file?id=" + Fox.Id));
    }

    /// <summary>Nothing of it stays: neither half a file nor an entry without one.</summary>
    [Fact]
    public async Task One_that_is_not_whole_or_not_in_order_is_refused()
    {
        await using var rig = await ServerRig.StartAsync(Device);
        using var window = await WindowAsync(rig);
        foreach (var (body, why) in new[]
        {
            (Body(Fox, File[..^1]), HttpStatusCode.Conflict), (Body(Fox, [.. File, 1]), HttpStatusCode.Conflict),
            (Body(Fox with { FileName = null }, File), HttpStatusCode.BadRequest), (Body(Fox with { FileName = "../fox.png" }, File), HttpStatusCode.BadRequest),
            (Body(Fox with { FileName = "fox.exe" }, File), HttpStatusCode.BadRequest), (Body(Fox with { Id = "../../fox" }, File), HttpStatusCode.BadRequest),
            (Body(Fox, File, length: -1), HttpStatusCode.BadRequest), (Body(Fox, File, length: int.MaxValue), HttpStatusCode.BadRequest),
        })
        {
            using var refused = await window.PostAsync("/brain/made/restored", body);
            Assert.Equal(why, refused.StatusCode);
            Assert.Empty((await LookAsync(window)).Made);
        }
        using (var taken = await window.PostAsync("/brain/made/restored", Body(Fox, File))) Assert.Equal(HttpStatusCode.NoContent, taken.StatusCode); // and nothing stands in the way of a good one
        Assert.Single((await LookAsync(window)).Made);
    }

    /// <summary>Only the app's own window may put anything there.</summary>
    [Fact]
    public async Task Nobody_else_can_put_something_into_the_library()
    {
        await using var rig = await ServerRig.StartAsync(Device);
        using var window = await WindowAsync(rig);
        using var stranger = new HttpClient { BaseAddress = window.BaseAddress };
        using var refused = await stranger.PostAsync("/brain/made/restored", Body(Fox, File));
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
    }
}
