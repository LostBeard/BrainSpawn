using System.ClientModel;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using BrainSpawn.Brain;
using OpenAI;
using OpenAI.Audio;
using Xunit.Abstractions;

namespace BrainSpawn.Server.Tests;

/// <summary>Saying a text, for the window and for other programs. With the real model, Whisper listens to it and writes it down.</summary>
public sealed class SpeakingTests(ITestOutputHelper output)
{
    static readonly string? Device = Environment.GetEnvironmentVariable("BRAINSPAWN_DEVICE") is { Length: > 0 } name ? name : null;

    static float[] Samples(byte[] pcm) => [.. MemoryMarshal.Cast<byte, short>(pcm).ToArray().Select(s => s / 32768f)];

    static string Words(string text) => string.Join(' ', text.ToLowerInvariant().Split([' ', '.', ',', '!', '?', '-'], StringSplitOptions.RemoveEmptyEntries));

    [Fact]
    public async Task What_cannot_be_said_is_refused_in_words_and_nothing_is_downloaded()
    {
        await using var rig = await ServerRig.StartAsync(Device);
        await using var api = await ApiServer.StartAsync(rig.Brain, ApiTests.FreePort());
        using var http = new HttpClient { BaseAddress = new Uri(api.Address) };
        async Task<(HttpStatusCode Status, string Why)> AskAsync(object body)
        {
            using var response = await http.PostAsJsonAsync("/v1/audio/speech", body);
            var text = await response.Content.ReadAsStringAsync();
            output.WriteLine($"{(int)response.StatusCode} {text}");
            return (response.StatusCode, JsonDocument.Parse(text).RootElement.GetProperty("error").GetProperty("message").GetString()!);
        }
        Assert.Equal((HttpStatusCode.NotFound, "Kokoro is not on this device yet. Download it in BrainSpawn: Settings, Voice."), await AskAsync(new { model = "tts-1", input = "Hello.", voice = "alloy" }));
        Assert.Equal((HttpStatusCode.NotFound, "The model 'gpt-5' does not speak. Use kokoro-82m."), await AskAsync(new { model = "gpt-5", input = "Hello.", voice = "alloy" }));
        var (status, why) = await AskAsync(new { model = "tts-1", input = "Hello.", voice = "nobody" });
        Assert.True(status == HttpStatusCode.BadRequest && why.StartsWith("There is no voice 'nobody'. There are af_heart, ") && why.Contains("bm_george"), why);
        Assert.Equal((HttpStatusCode.BadRequest, "'input' is missing: the text to say."), await AskAsync(new { model = "tts-1", input = " " }));
        foreach (var other in new[] { "aac", "flac" }) Assert.Contains($"cannot be made as '{other}'", (await AskAsync(new { model = "tts-1", input = "Hello.", response_format = other })).Why);
        Assert.Contains("speed", (await AskAsync(new { model = "tts-1", input = "Hello.", speed = 1.5 })).Why);
        using var broken = await http.PostAsync("/v1/audio/speech", new StringContent("Hello."));
        Assert.Equal(HttpStatusCode.BadRequest, broken.StatusCode);
        using var get = await http.GetAsync("/v1/audio/speech");
        Assert.Equal(HttpStatusCode.MethodNotAllowed, get.StatusCode);

        using var window = await rig.WindowAsync();
        async Task<(HttpStatusCode, string)> SayAsync(string voice, string text)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/brain/speak?voice=" + voice) { Headers = { { "Origin", window.BaseAddress!.GetLeftPart(UriPartial.Authority) } }, Content = new StringContent(text) };
            using var response = await window.SendAsync(request);
            return (response.StatusCode, await response.Content.ReadAsStringAsync());
        }
        Assert.Equal((HttpStatusCode.Conflict, "Kokoro is not on this device yet."), await SayAsync("kokoro:af_heart", "Hello."));
        Assert.Equal((HttpStatusCode.BadRequest, ""), await SayAsync("nobody", "Hello."));
        Assert.DoesNotContain(Directory.EnumerateFiles(rig.DataPath, "*", SearchOption.AllDirectories), f => f.Contains("okoro"));
    }

    [Fact]
    public void All_voices_have_a_name_and_a_language()
    {
        Assert.Equal(28, NaturalVoice.All.Count);
        Assert.Equal(new NaturalVoice("kokoro:af_heart", "Heart", "en-US"), NaturalVoice.Default);
        Assert.Contains(new NaturalVoice("kokoro:bm_george", "George", "en-GB"), NaturalVoice.All);
        foreach (var name in new[] { "alloy", "echo", "fable", "onyx", "nova" }) Assert.NotNull(NaturalVoice.Find(name)); // OpenAI's first ones
        var text = string.Concat(Enumerable.Repeat("The bread is ready, and the table is laid. ", 30));
        var parts = NaturalVoice.Parts(text);
        Assert.All(parts, p => Assert.InRange(p.Length, 1, NaturalVoice.LongestPart));
        Assert.Equal(["One. Two.", "This one is a good deal longer than that, and has to be alone because of it, or nearly so.", "Three."],
            NaturalVoice.Parts("One. Two. This one is a good deal longer than that, and has to be alone because of it, or nearly so. Three.", NaturalVoice.ShortPart));
        Assert.Equal(Words(text), Words(string.Join(' ', parts)));
    }

    [ModelsFact]
    public async Task OpenAIs_client_gets_a_sound_file_whose_words_can_be_understood()
    {
        await using var brain = new NativeBrain(ModelsFactAttribute.Folder!, output.WriteLine, Device);
        await using var api = await ApiServer.StartAsync(brain, ApiTests.FreePort());
        var client = new OpenAIClient(new ApiKeyCredential("anything"), new OpenAIClientOptions { Endpoint = new Uri(api.Address + "/v1"), NetworkTimeout = TimeSpan.FromMinutes(5) }).GetAudioClient("tts-1");
        const string Text = "Good morning. The bread is ready.";
        foreach (var voice in new[] { GeneratedSpeechVoice.Alloy, new GeneratedSpeechVoice("bm_george") })
        {
            var clock = Stopwatch.StartNew();
            var file = (await client.GenerateSpeechAsync(Text, voice, new() { ResponseFormat = GeneratedSpeechFormat.Wav })).Value.ToArray();
            Assert.Equal(("RIFF", "WAVE", 24_000, file.Length - 44), (Encoding.ASCII.GetString(file, 0, 4), Encoding.ASCII.GetString(file, 8, 4), BitConverter.ToInt32(file, 24), BitConverter.ToInt32(file, 40)));
            var heard = await brain.HearAsync(Samples(file[44..]), 24_000, "en");
            output.WriteLine($"{voice}: {(file.Length - 44) / 48_000.0:0.0} s of sound in {clock.Elapsed.TotalSeconds:0.0} s with the listening: {heard}");
            Assert.Equal(Words(Text), Words(heard));
        }
        foreach (var format in new GeneratedSpeechFormat?[] { null, GeneratedSpeechFormat.Opus }) // without a wish it is MP3, as OpenAI's is
        {
            var file = (await client.GenerateSpeechAsync(Text, GeneratedSpeechVoice.Alloy, format is null ? null : new() { ResponseFormat = format })).Value.ToArray();
            Assert.StartsWith(format is null ? "ID3" : "OggS", Encoding.ASCII.GetString(file, 0, 4));
            var heard = await brain.HearAsync(file, "en");
            output.WriteLine($"{format?.ToString() ?? "no wish"}: {file.Length:N0} bytes: {heard}");
            Assert.Equal(Words(Text), Words(heard));
        }
        Assert.Contains((await brain.ActivityAsync()).Loaded, m => m.Name == "kokoro-82m");
        Assert.True(await brain.FreeAsync());
        Assert.Empty((await brain.ActivityAsync()).Loaded);
    }

    /// <summary>A long text begins to sound while the rest is still being made, and whoever hangs up is not talked to any longer.</summary>
    [ModelsFact]
    public async Task A_long_text_arrives_part_by_part_and_can_be_stopped()
    {
        await using var brain = new NativeBrain(ModelsFactAttribute.Folder!, output.WriteLine, Device);
        await using var api = await ApiServer.StartAsync(brain, ApiTests.FreePort());
        using var http = new HttpClient { BaseAddress = new Uri(api.Address), Timeout = TimeSpan.FromMinutes(5) };
        const string First = "Mix the flour with the water and a little salt, and let it rest for half an hour while you clean the table. ", Second = "Then fold the dough four times, cover it with a cloth, and leave it in a warm place until it is twice as large. ";
        var text = First + Second + First + Second;
        Assert.True(NaturalVoice.Parts(text).Count >= 2);
        async Task<HttpResponseMessage> SayAsync(string text, CancellationToken stop = default) => await http.SendAsync(new(HttpMethod.Post, "/v1/audio/speech")
        {
            Content = JsonContent.Create(new { model = "kokoro-82m", input = text, voice = "af_heart", response_format = "pcm" }),
        }, HttpCompletionOption.ResponseHeadersRead, stop);

        var clock = Stopwatch.StartNew();
        using var response = await SayAsync(text);
        await using var stream = await response.Content.ReadAsStreamAsync();
        var sound = new MemoryStream();
        var piece = new byte[1 << 16];
        double? first = null;
        for (int read; (read = await stream.ReadAsync(piece)) > 0; sound.Write(piece, 0, read)) first ??= clock.Elapsed.TotalSeconds;
        var all = clock.Elapsed.TotalSeconds;
        output.WriteLine($"{sound.Length / 48_000.0:0.0} s of sound: the first after {first:0.0} s, all after {all:0.0} s");
        Assert.Equal(("audio/pcm", 0L), (response.Content.Headers.ContentType!.MediaType, sound.Length % 2));
        Assert.True(first < all * 0.45, "The first sentence was not heard before others were made."); // it is one of four, and waits for the model
        var heard = Words(await brain.HearAsync(Samples(sound.ToArray()), 24_000, "en"));
        output.WriteLine(heard);
        Assert.True(heard.StartsWith("mix the flour with the water") && heard.Contains("twice as large"), heard);

        using var enough = new CancellationTokenSource();
        var cut = await SayAsync(text, enough.Token);
        await (await cut.Content.ReadAsStreamAsync()).ReadExactlyAsync(piece.AsMemory(0, 1000));
        enough.Cancel();
        cut.Dispose();
        using var next = await SayAsync("Good night.");
        Assert.True((await next.Content.ReadAsByteArrayAsync()).Length > 20_000); // it comes after the part that was being made
        var idle = false;
        for (var i = 0; i < 20 && !(idle = await brain.FreeAsync()); i++) await Task.Delay(100); // the end of a request is told a moment after its last byte
        Assert.True(idle, "It goes on with what nobody hears.");
    }

    /// <summary>Quitting the app while something is read. The chip's memory was taken away from under the sentence it was at.</summary>
    [ModelsFact]
    public async Task Closing_in_the_middle_of_a_text_ends_it_first()
    {
        var brain = new NativeBrain(ModelsFactAttribute.Folder!, output.WriteLine, Device);
        var (heard, parts) = (new TaskCompletionSource(), 0);
        var saying = brain.SpeakAsync("Good morning. " + string.Concat(Enumerable.Repeat("Mix the flour with the water and a little salt, and let it rest for half an hour. ", 4)), NaturalVoice.Default, sound =>
        {
            parts++;
            heard.TrySetResult();
            return Task.CompletedTask;
        });
        await await Task.WhenAny(heard.Task, saying);
        await Task.Delay(1000); // the next part is at work now
        var clock = Stopwatch.StartNew();
        await brain.DisposeAsync();
        output.WriteLine($"closed after {clock.Elapsed.TotalSeconds:0.0} s and {parts} parts");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => saying);
        Assert.InRange(parts, 1, 2);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => brain.SpeakAsync("Good night.", NaturalVoice.Default, _ => Task.CompletedTask)); // and nothing begins any more
    }

    [ModelsFact]
    public async Task The_model_and_its_voices_go_together()
    {
        var folder = Directory.CreateTempSubdirectory("brainspawn-voice-").FullName;
        try
        {
            foreach (var file in Directory.GetFiles(ModelsFactAttribute.Folder!, "*Kokoro*")) File.Copy(file, Path.Combine(folder, Path.GetFileName(file)));
            await using var brain = new NativeBrain(folder, _ => { }, Device, () => []);
            async Task<ModelState> StateAsync() => (await brain.StateAsync()).Models.Single(m => m.Name == "kokoro-82m");
            var here = await StateAsync();
            Assert.Equal((true, ModelCatalogue.ForSpeaking.Bytes), (here.Complete, here.Bytes));
            File.Delete(Directory.GetFiles(folder, "*bm_lewis.bin").Single());
            Assert.False((await StateAsync()).Complete);
            Assert.True(await brain.DeleteAsync("kokoro-82m"));
            Assert.Empty(Directory.GetFiles(folder));
        }
        finally { Directory.Delete(folder, true); }
    }

}
