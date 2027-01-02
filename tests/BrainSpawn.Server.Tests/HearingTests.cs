using System.Buffers.Binary;
using System.ClientModel;
using System.Net;
using System.Runtime.InteropServices;
using System.Text.Json;
using BrainSpawn.Brain;
using OpenAI;
using OpenAI.Audio;
using Xunit.Abstractions;

namespace BrainSpawn.Server.Tests;

/// <summary>Writing down what is said, with the real model: a voice says "Good morning. The bread is ready."</summary>
public sealed class HearingTests(ITestOutputHelper output)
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
        Assert.Equal((HttpStatusCode.Conflict, "Whisper tiny isn't on this device yet."), (status, text));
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

    static OpenAIClient Client(string address) => new(new ApiKeyCredential("anything"), new OpenAIClientOptions { Endpoint = new Uri(address + "/v1"), NetworkTimeout = TimeSpan.FromMinutes(5) });

    /// <summary>A WAV file as other programs write them: any number of channels, any kind of number, and with something else before the sound.</summary>
    static byte[] WaveOf(float[] sound, int rate, int channels, int bits, bool floats = false, bool extensible = false)
    {
        var (width, file) = (bits / 8, new MemoryStream());
        var fmt = new byte[extensible ? 40 : 16];
        var kind = (short)(floats ? 3 : 1);
        BinaryPrimitives.WriteInt16LittleEndian(fmt, extensible ? unchecked((short)0xFFFE) : kind);
        BinaryPrimitives.WriteInt16LittleEndian(fmt.AsSpan(2), (short)channels);
        BinaryPrimitives.WriteInt32LittleEndian(fmt.AsSpan(4), rate);
        BinaryPrimitives.WriteInt32LittleEndian(fmt.AsSpan(8), rate * channels * width);
        BinaryPrimitives.WriteInt16LittleEndian(fmt.AsSpan(12), (short)(channels * width));
        BinaryPrimitives.WriteInt16LittleEndian(fmt.AsSpan(14), (short)bits);
        if (extensible) (fmt[16], fmt[18], fmt[24]) = (22, (byte)bits, (byte)kind);
        var data = new byte[sound.Length * channels * width];
        for (var i = 0; i < sound.Length * channels; i++)
        {
            var at = data.AsSpan(i * width);
            var s = (double)sound[i / channels];
            if (floats && bits == 64) BinaryPrimitives.WriteDoubleLittleEndian(at, s);
            else if (floats) BinaryPrimitives.WriteSingleLittleEndian(at, (float)s);
            else if (bits == 8) at[0] = (byte)Math.Clamp(Math.Round(s * 128) + 128, 0, 255);
            else
            {
                var number = (long)Math.Round(s * (1L << (bits - 1)));
                for (var b = 0; b < width; b++) at[b] = (byte)(number >> (8 * b));
            }
        }
        void Chunk(string name, byte[] content)
        {
            file.Write(System.Text.Encoding.ASCII.GetBytes(name));
            file.Write(BitConverter.GetBytes(content.Length));
            file.Write(content);
        }
        file.Write("RIFF\0\0\0\0WAVE"u8); // some programs never fill in the length
        Chunk("LIST", new byte[26]);
        Chunk("fmt ", fmt);
        Chunk("data", data);
        return file.ToArray();
    }

    [Theory]
    [InlineData(1, 8, false, false)]
    [InlineData(2, 16, false, false)]
    [InlineData(1, 24, false, false)]
    [InlineData(6, 24, false, true)]
    [InlineData(2, 32, false, true)]
    [InlineData(2, 32, true, false)]
    [InlineData(1, 64, true, false)]
    public void Wave_files_of_other_programs_are_read(int channels, int bits, bool floats, bool extensible)
    {
        var sound = Bread()[12_000..36_000];
        var (read, rate) = Wave.Read(WaveOf(sound, 44_100, channels, bits, floats, extensible), mixed: true);
        Assert.Equal((44_100, sound.Length), (rate, read.Length));
        var most = bits == 8 ? 1 / 127f : 1e-4f;
        for (var i = 0; i < sound.Length; i++) Assert.InRange(read[i] - sound[i], -most, most);
        if (channels > 1) Assert.Throws<ArgumentException>(() => Wave.Read(WaveOf(sound, 44_100, channels, bits, floats, extensible))); // a voice to imitate is recorded here, with one
    }

    [Fact]
    public async Task What_cannot_be_heard_is_refused_in_words()
    {
        await using var rig = await ServerRig.StartAsync(Device);
        await using var api = await ApiServer.StartAsync(rig.Brain, ApiTests.FreePort());
        using var http = new HttpClient { BaseAddress = new Uri(api.Address) };
        async Task<(HttpStatusCode, string)> AskAsync(byte[]? file, params (string Name, string Value)[] fields)
        {
            using var form = new MultipartFormDataContent();
            if (file is not null) form.Add(new ByteArrayContent(file), "file", "a.wav");
            foreach (var (name, value) in fields) form.Add(new StringContent(value), name);
            return await ToldAsync(await http.PostAsync("/v1/audio/transcriptions", form));
        }
        static async Task<(HttpStatusCode, string)> ToldAsync(HttpResponseMessage response) =>
            (response.StatusCode, JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("error").GetProperty("message").GetString()!);
        var bread = WaveOf(Bread(), 24_000, 1, 16);
        Assert.Equal((HttpStatusCode.NotFound, "Whisper tiny isn't on this device yet. Download it in BrainSpawn: the microphone in a chat asks for it."), await AskAsync(bread, ("model", "whisper-1")));
        Assert.Equal((HttpStatusCode.NotFound, "The model 'gpt-5' can't transcribe speech. Use whisper-tiny."), await AskAsync(bread, ("model", "gpt-5")));
        Assert.Equal((HttpStatusCode.BadRequest, "'file' is missing: the sound."), await AskAsync(null, ("model", "whisper-1")));
        Assert.Contains("There is no answer as 'diarized_json'", (await AskAsync(bread, ("response_format", "diarized_json"))).Item2);
        Assert.Contains("not for single words", (await AskAsync(bread, ("response_format", "verbose_json"), ("timestamp_granularities[]", "word"))).Item2);
        Assert.Contains("isn't on this device yet", (await AskAsync(bread, ("response_format", "srt"))).Item2);
        Assert.Contains("short code", (await AskAsync(bread, ("language", "English"))).Item2);
        Assert.Contains("multipart/form-data", (await ToldAsync(await http.PostAsync("/v1/audio/transcriptions", new StringContent("Hello.")))).Item2);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await http.GetAsync("/v1/audio/transcriptions")).StatusCode);
        Assert.DoesNotContain(Directory.EnumerateFiles(rig.DataPath, "*", SearchOption.AllDirectories), f => f.Contains("whisper"));
    }

    /// <summary>The same words with their times, as OpenAI's own client asks for them, and as subtitles.</summary>
    [ModelsFact]
    public async Task OpenAIs_client_gets_the_times_and_subtitles()
    {
        await using var brain = new NativeBrain(ModelsFactAttribute.Folder!, output.WriteLine, Device);
        await using var api = await ApiServer.StartAsync(brain, ApiTests.FreePort());
        var client = Client(api.Address).GetAudioClient("whisper-1");
        var (bread, rate) = (Bread(), 24_000);
        var file = WaveOf([.. new float[3 * rate], .. bread], rate, 1, 16); // it begins after three seconds
        async Task<OpenAI.Audio.AudioTranscription> AskAsync(OpenAI.Audio.AudioTranscriptionFormat format) => (await client.TranscribeAudioAsync(new MemoryStream(file), "a.wav", new() { ResponseFormat = format, Language = "en" })).Value;
        var told = await AskAsync(OpenAI.Audio.AudioTranscriptionFormat.Verbose);
        output.WriteLine(string.Join(" | ", told.Segments.Select(s => $"{s.StartTime.TotalSeconds:0.00}-{s.EndTime.TotalSeconds:0.00} {s.Text}")));
        Assert.Equal(3 + ((double)bread.Length / rate), told.Duration!.Value.TotalSeconds, 0.1);
        Assert.Contains("bread is ready", told.Text);
        Assert.InRange(told.Segments[0].StartTime.TotalSeconds, 2, 4.5);
        Assert.All(told.Segments, s => Assert.InRange(s.EndTime, s.StartTime, told.Duration.Value));
        Assert.Matches(@"^1\n00:00:0[234],\d{3} --> 00:00:0\d,\d{3}\n", (await AskAsync(OpenAI.Audio.AudioTranscriptionFormat.Srt)).Text);
        Assert.StartsWith("WEBVTT\n\n00:00:0", (await AskAsync(OpenAI.Audio.AudioTranscriptionFormat.Vtt)).Text);
    }

    /// <summary>OpenAI's own client sends the files, as WAV, FLAC, MP3 and Ogg Opus. A damaged one is no more than a refusal.</summary>
    [ModelsFact]
    public async Task OpenAIs_client_has_sound_files_of_every_kind_written_down()
    {
        await using var brain = new NativeBrain(ModelsFactAttribute.Folder!, output.WriteLine, Device);
        await using var api = await ApiServer.StartAsync(brain, ApiTests.FreePort());
        var client = Client(api.Address).GetAudioClient("whisper-1");
        const string Said = "Good morning, the bread is ready.";
        List<(string Kind, byte[] File)> files = [("wav", WaveOf(Bread(), 24_000, 2, 24))];
        foreach (var kind in AnySound.Kinds.Keys)
        {
            files.Add((kind, await brain.PackAsync(kind, Bread(), 24_000)));
            Assert.Contains(Wave.MadeByAiWords, System.Text.Encoding.Latin1.GetString(files[^1].File));
        }
        async Task<string> HearAsync(string kind, byte[] file)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var text = (await client.TranscribeAudioAsync(new MemoryStream(file), "sound." + kind)).Value.Text;
            output.WriteLine($"{kind}, {file.Length:N0} bytes, {clock.Elapsed.TotalSeconds:0.0} s: {text}");
            return text;
        }
        Assert.Equal(400, (await Assert.ThrowsAsync<ClientResultException>(() => HearAsync("flac", [.. "fLaC"u8, .. new byte[60]]))).Status);
        foreach (var (kind, file) in files) Assert.Equal(Said, await HearAsync(kind, file));
        Assert.InRange(files.Single(f => f.Kind == "mp3").File.Length, 10_000, files[0].File.Length / 5);
        Assert.InRange(files.Single(f => f.Kind == "flac").File.Length, 10_000, files[0].File.Length / 2); // that one has two channels with 24 bits

        var noise = new byte[20_000];
        new Random(1).NextBytes(noise);
        foreach (var (kind, file) in files)
        {
            byte[] broken = [.. file[..(kind == "opus" ? 40 : 16)], .. noise];
            var no = await Assert.ThrowsAsync<ClientResultException>(() => HearAsync(kind, broken));
            output.WriteLine($"{kind}: {no.Message}");
            Assert.Equal(400, no.Status);
        }
        Assert.Equal(400, (await Assert.ThrowsAsync<ClientResultException>(() => HearAsync("m4a", noise))).Status);
        // Cut off anywhere, or with a wrong byte at its beginning: words or a refusal, and always an answer.
        var chance = new Random(2);
        foreach (var (kind, file) in files)
            for (var i = 0; i < 12; i++)
            {
                byte[] hurt = i < 4 ? file[..chance.Next(1, file.Length)] : [.. file];
                if (i >= 4) hurt[chance.Next(4, Math.Min(120, hurt.Length))] ^= (byte)chance.Next(1, 256);
                try { await HearAsync(kind, hurt).WaitAsync(TimeSpan.FromMinutes(1)); }
                catch (ClientResultException no) { Assert.True(no.Status == 400, $"{kind} {i}: {no.Message}"); }
            }
        Assert.Equal(Said, await HearAsync("mp3", files.Single(f => f.Kind == "mp3").File)); // and goes on
    }

    /// <summary>Speech of minutes, as a program that reads a page aloud asks for it. A chip gets it in parts: Windows takes a chip away from a program that keeps it busy for two seconds.</summary>
    [Theory]
    [InlineData("mp3", 10)]
    [InlineData("opus", 10)]
    [InlineData("mp3", 60)]
    [InlineData("opus", 60)]
    [InlineData("mp3", 150)]
    [InlineData("opus", 150)]
    public async Task Long_speech_becomes_a_file_and_comes_back(string kind, int seconds)
    {
        await using var rig = await ServerRig.StartAsync(Device);
        var bread = Bread();
        var sound = new float[seconds * 24_000];
        for (var i = 0; i < sound.Length; i++) sound[i] = bread[i % bread.Length];
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var file = await rig.Brain.PackAsync(kind, sound, 24_000);
        var packed = clock.Elapsed;
        var (read, rate) = await rig.Brain.UnpackAsync(file);
        output.WriteLine($"{kind}, {seconds} s: {file.Length:N0} bytes, packed in {packed.TotalSeconds:0.0} s, read in {(clock.Elapsed - packed).TotalSeconds:0.0} s, {read.Length:N0} samples at {rate:N0}");
        Assert.InRange((double)read.Length / rate, seconds - 0.1, seconds + 0.2);
        // As loud at its end as at its beginning: nothing was left out on the way.
        double Loudness(float[] of, int hz, double from) => Math.Sqrt(of.Skip((int)(from * hz)).Take(hz * 3).Average(s => (double)s * s));
        foreach (var from in new[] { 0.0, seconds / 2.0, seconds - 4 }) Assert.InRange(Loudness(read, rate, from) / Loudness(sound, 24_000, from), 0.8, 1.25);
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
