using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using BrainSpawn.Brain;

namespace BrainSpawn.Server.Tests;

/// <summary>Whether there is a newer version of a model, asked where it really comes from, with the real 1 MB model.</summary>
public sealed class ModelUpdateTests
{
    internal const string Toy = "tinystories:260k";
    static readonly string? Device = Environment.GetEnvironmentVariable("BRAINSPAWN_DEVICE") is { Length: > 0 } name ? name : null;

    internal static async Task DownloadAsync(NativeBrain brain)
    {
        Assert.True(await brain.DownloadAsync(Toy));
        await ArrivedAsync(brain);
        // The engine takes a download off its own list a moment after we do, and compares no model before that: mostly within half a second, but on a busy computer a test was faster.
        for (var i = 0; i < 100 && (await brain.UpdatesAsync(default)).Count == 0; i++) await Task.Delay(100);
    }

    internal static async Task ArrivedAsync(NativeBrain brain)
    {
        for (var i = 0; i < 600; i++)
        {
            if ((await brain.StateAsync()).Models.FirstOrDefault(m => m.Name == Toy) is { Complete: true, Download: null } && Closed(FileOf(brain))) return;
            await Task.Delay(100);
        }
        Assert.Fail("The model did not arrive within a minute.");
    }

    /// <summary>The download lets go of the file a moment after it is complete.</summary>
    static bool Closed(string file)
    {
        try { using var alone = File.Open(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None); return true; }
        catch (IOException) { return false; }
    }

    static string FileOf(NativeBrain brain) => Directory.GetFiles(brain.Folder, "*stories260K.gguf").Single();
    static string HashOf(string file) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(file)));

    /// <summary>As if an older version had been downloaded: other bytes of the same length, and their hash beside them.</summary>
    internal static void MakeOlder(NativeBrain brain, bool recorded = true)
    {
        var (file, about) = (FileOf(brain), FileOf(brain) + ".meta");
        var bytes = File.ReadAllBytes(file);
        bytes[^1] ^= 1;
        File.WriteAllBytes(file, bytes);
        var lines = File.ReadAllLines(about).Where(l => !l.StartsWith("sha256=") && !l.StartsWith("etag="));
        File.WriteAllLines(about, recorded ? lines.Append("etag=\"an-older-one\"").Append("sha256=" + HashOf(file)) : lines);
    }

    [Fact]
    public async Task A_newer_version_is_found_and_comes_with_the_next_download()
    {
        await using var rig = await ServerRig.StartAsync(Device);
        using var window = await rig.WindowAsync();
        async Task<List<ModelUpdate>> LookAsync() => (await window.GetFromJsonAsync("/brain/models/updates", BrainJson.Default.ListModelUpdate))!;
        Assert.Empty(await LookAsync()); // nothing is here
        await DownloadAsync(rig.Brain);
        var published = HashOf(FileOf(rig.Brain));
        Assert.Equal((Toy, false, true), Assert.Single(await LookAsync()) is var same ? (same.Name, same.Newer, same.Known) : default);

        MakeOlder(rig.Brain);
        var update = Assert.Single(await LookAsync());
        Assert.Equal((true, true, ModelCatalogue.Find(Toy)!.Bytes), (update.Newer, update.Known, update.Bytes));
        Assert.NotEqual(published, HashOf(FileOf(rig.Brain))); // asking downloads nothing
        Assert.True(await rig.Brain.DeleteAsync(Toy)); // a download alone changes nothing in SpawnDev.AI 1.8.1
        await DownloadAsync(rig.Brain);
        for (var i = 0; i < 100 && HashOf(FileOf(rig.Brain)) != published; i++) await Task.Delay(100);
        Assert.Equal(published, HashOf(FileOf(rig.Brain)));
        Assert.False(Assert.Single(await LookAsync()).Newer);
    }

    [Fact]
    public async Task A_version_that_nobody_recorded_is_found_out_by_reading_the_file()
    {
        await using var rig = await ServerRig.StartAsync(Device);
        using var window = await rig.WindowAsync();
        await DownloadAsync(rig.Brain);
        MakeOlder(rig.Brain, recorded: false);
        var unknown = Assert.Single((await window.GetFromJsonAsync("/brain/models/updates", BrainJson.Default.ListModelUpdate))!);
        Assert.Equal((false, false, true), (unknown.Newer, unknown.Known, unknown.CanCheck));
        Assert.False(string.IsNullOrWhiteSpace(unknown.Why));
        window.DefaultRequestHeaders.Add("Origin", window.BaseAddress!.GetLeftPart(UriPartial.Authority));
        using (var response = await window.PostAsync("/brain/models/check?name=" + Uri.EscapeDataString(Toy), null))
            Assert.True((await response.Content.ReadFromJsonAsync(BrainJson.Default.ModelUpdate))!.Newer);
        Assert.True(Assert.Single((await window.GetFromJsonAsync("/brain/models/updates", BrainJson.Default.ListModelUpdate))!).Newer); // and it is remembered
        using var none = await window.PostAsync("/brain/models/check?name=qwen3%3A0.6b-q8_0", null);
        Assert.Equal(HttpStatusCode.NotFound, none.StatusCode);
    }
}
