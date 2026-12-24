using System.Net;
using System.Runtime.InteropServices;
using BrainSpawn.Brain;

namespace BrainSpawn.Server.Tests;

/// <summary>Writing down what is said, with the real model: a voice says "Good morning. The bread is ready."</summary>
public sealed class HearingTests
{
    static readonly string? Device = Environment.GetEnvironmentVariable("BRAINSPAWN_DEVICE") is { Length: > 0 } name ? name : null;

    static float[] Bread()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(folder!.FullName, "BrainSpawn.slnx"))) folder = folder.Parent;
        return [.. MemoryMarshal.Cast<byte, short>(File.ReadAllBytes(Path.Combine(folder.FullName, "tests", "sounds", "bread.wav")).AsSpan(44)).ToArray().Select(s => s / 32768f)];
    }

    static async Task<(HttpStatusCode Status, string Text)> HearAsync(HttpClient window, string query, byte[] sound)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/brain/hear" + query) { Headers = { { "Origin", window.BaseAddress!.GetLeftPart(UriPartial.Authority) } }, Content = new ByteArrayContent(sound) };
        using var response = await window.SendAsync(request);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    /// <summary>The user agrees to a download, or there is none.</summary>
    [Fact]
    public async Task Without_its_model_it_says_so_and_downloads_nothing()
    {
        await using var rig = await ServerRig.StartAsync(Device);
        using var window = await rig.WindowAsync();
        var (status, text) = await HearAsync(window, "?rate=24000&language=en", MemoryMarshal.AsBytes(Bread().AsSpan()).ToArray());
        Assert.Equal((HttpStatusCode.Conflict, "Whisper tiny is not on this device yet."), (status, text));
        Assert.Equal(HttpStatusCode.BadRequest, (await HearAsync(window, "?rate=24000", [])).Status);
        Assert.DoesNotContain(Directory.EnumerateFiles(rig.DataPath, "*", SearchOption.AllDirectories), f => f.Contains("whisper"));
    }

    /// <summary>Also while a chat is answered on the same chip, and the model leaves the memory when it is asked to.</summary>
    [ModelsFact]
    public async Task What_is_said_is_written_down_also_beside_a_chat()
    {
        await using var brain = new NativeBrain(ModelsFactAttribute.Folder!, _ => { }, Device);
        await using var api = await ApiServer.StartAsync(brain, ApiTests.FreePort());
        using var http = new HttpClient { BaseAddress = new Uri(api.Address), Timeout = TimeSpan.FromMinutes(5) };
        Task<string> TellAsync() => Task.Run(async () => await (await http.PostAsync("/api/generate", new StringContent("""{"model":"tinystories:260k","prompt":"Once","stream":false,"options":{"num_predict":80,"temperature":0}}"""))).Content.ReadAsStringAsync());
        static string Said(string answer) => System.Text.Json.JsonDocument.Parse(answer).RootElement.GetProperty("response").GetString()!;
        var alone = Said(await TellAsync());

        var hearing = brain.HearAsync(Bread(), 24_000, "en");
        var beside = Said(await TellAsync());
        Assert.Equal("Good morning, the bread is ready.", await hearing);
        Assert.Equal(alone, beside);

        Assert.Contains((await brain.ActivityAsync()).Loaded, m => m.Name == "whisper-tiny");
        Assert.True(await brain.FreeAsync());
        Assert.Empty((await brain.ActivityAsync()).Loaded);
        Assert.Equal("Good morning, the bread is ready.", await brain.HearAsync(Bread(), 24_000, "en")); // and comes back
    }

    [ModelsFact]
    public async Task The_model_is_three_files_and_all_of_them_go()
    {
        var folder = Directory.CreateTempSubdirectory("brainspawn-ears-").FullName;
        try
        {
            foreach (var file in Directory.GetFiles(ModelsFactAttribute.Folder!, "*whisper-tiny*")) File.Copy(file, Path.Combine(folder, Path.GetFileName(file)));
            await using var brain = new NativeBrain(folder, _ => { }, Device, () => []);
            async Task<ModelState> StateAsync() => (await brain.StateAsync()).Models.Single(m => m.Name == "whisper-tiny");
            var here = await StateAsync();
            Assert.Equal((true, ModelCatalogue.ForListening.Bytes), (here.Complete, here.Bytes));
            File.Delete(Directory.GetFiles(folder, "*encoder_model.onnx").Single());
            File.Delete(Directory.GetFiles(folder, "*encoder_model.onnx.meta").Single());
            Assert.False((await StateAsync()).Complete);
            Assert.True(await brain.DeleteAsync("whisper-tiny"));
            Assert.Empty(Directory.GetFiles(folder));
        }
        finally { Directory.Delete(folder, true); }
    }
}
