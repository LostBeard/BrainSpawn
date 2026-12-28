using System.Net;
using System.Text;
using BrainSpawn.Brain;
using SpawnDev.ILGPU.ML.Pipelines;
using Xunit.Abstractions;

namespace BrainSpawn.Server.Tests;

/// <summary>Speech with the voice of a person, who has read a few words aloud. In the tests a natural voice is that person.</summary>
public sealed class OwnVoiceTests(ITestOutputHelper output)
{
    static readonly string? Device = Environment.GetEnvironmentVariable("BRAINSPAWN_DEVICE") is { Length: > 0 } name ? name : null;
    static readonly float[] Tone = [.. Enumerable.Range(0, 8 * NaturalVoice.Rate).Select(i => MathF.Sin(i * .05f) / 2)];

    static byte[] Floats(float[] sound) => System.Runtime.InteropServices.MemoryMarshal.AsBytes(sound.AsSpan()).ToArray();
    static byte[] FileOf(float[] sound) => [.. Wave.Header(sound.Length * 4L, floats: true), .. Floats(sound)];

    /// <summary>Puts a recording into a library as if it had been listened to.</summary>
    internal static async Task<Creation> PutAsync(string folder, string name)
    {
        var file = FileOf(Tone);
        var recording = Creation.Record(name, 8) with { Bytes = file.Length };
        recording = recording with { FileName = recording.NameOfFile() };
        Directory.CreateDirectory(Path.Combine(folder, "about"));
        await File.WriteAllBytesAsync(Path.Combine(folder, recording.FileName), file);
        await File.WriteAllTextAsync(Path.Combine(folder, "about", recording.Id + ".json"), System.Text.Json.JsonSerializer.Serialize(recording, BrainJson.Default.Creation));
        return recording;
    }

    [Fact]
    public void Sound_files_are_read_as_they_were_written()
    {
        var (floats, rate) = Wave.Read(FileOf(Tone));
        Assert.Equal(Tone, floats);
        Assert.Equal(NaturalVoice.Rate, rate);
        var samples = Wave.Short(Tone);
        byte[] file = [.. Wave.Header(samples.Length, after: Wave.MadeByAi.Length, rate: 16_000), .. samples, .. Wave.MadeByAi];
        Assert.Equal(file.Length - 8, BitConverter.ToInt32(file, 4)); // what follows the samples belongs to the file
        (floats, rate) = Wave.Read(file);
        Assert.Equal((Tone.Length, 16_000), (floats.Length, rate));
        Assert.All(floats.Zip(Tone), p => Assert.InRange(p.First - p.Second, -1e-4f, 1e-4f));
        byte[] before = [.. file[..36], .. Wave.MadeByAi, .. file[36..]]; // other programs write such things before the samples
        Assert.Equal(floats, Wave.Read(before).Sound);
        Assert.Contains("made by AI", Encoding.ASCII.GetString(Wave.MadeByAi));
        Assert.Equal(0, Wave.MadeByAi.Length % 2);
        Assert.Equal(Wave.MadeByAi.Length - 8, BitConverter.ToInt32(Wave.MadeByAi, 4));
    }

    public static TheoryData<string, byte[]> NoSounds => new()
    {
        { "nothing", [] }, { "words", "This is no sound at all, whatever its name says."u8.ToArray() }, { "only a beginning", FileOf(Tone)[..36] }, { "two channels", With(22, 2) }, { "a strange size", With(34, 24) },
        { "no speed", With(24, 0) }, { "not a number", [.. Wave.Header(4, floats: true), .. BitConverter.GetBytes(float.NaN)] }, { "a chunk that never ends", [.. "RIFF\0\0\0\0WAVEjunk"u8, 255, 255, 255, 255, 1, 2, 3] },
    };

    static byte[] With(int at, byte value)
    {
        var file = FileOf(Tone);
        (file[at], file[at + 1]) = (value, 0);
        return file;
    }

    [Theory]
    [MemberData(nameof(NoSounds))]
    public void What_is_no_sound_is_refused_in_words(string what, byte[] file) => Assert.StartsWith("That is no sound that can be read here", Assert.Throws<ArgumentException>(() => { Wave.Read(file); output.WriteLine(what); }).Message);

    [Theory]
    [InlineData(RecordedVoice.ToRead, true)]
    [InlineData("this is my own voice and i agree that this device may speak with it the garden is quite and the bird sing before the sun is up", true)] // two words were misheard
    [InlineData("The garden is quiet, and the birds sing before the sun is up.", false)] // the half that matters is missing
    [InlineData("Good morning. The bread is ready.", false)]
    [InlineData("This is my own voice.", false)]
    [InlineData(" ... ", false)]
    public void A_recording_is_kept_only_if_the_person_has_agreed_in_it(string heard, bool good)
    {
        var wrong = RecordedVoice.WrongWords(heard);
        output.WriteLine(wrong ?? "kept");
        Assert.Equal(good, wrong is null);
    }

    [Fact]
    public void Only_a_recording_lends_its_voice()
    {
        var recording = Creation.Record("  Anna ", 9) with { FileName = "Voice of Anna.wav" };
        Assert.Equal((Creation.Recording, "Anna", RecordedVoice.ToRead, 9), (recording.Kind, recording.Voice, recording.Prompt, recording.Seconds));
        Assert.Equal($"Voice of Anna {recording.Id[..6]}.wav", recording.NameOfFile());
        Assert.Equal(recording, Creation.Checked(recording));
        Assert.Throws<ArgumentException>(() => Creation.Wish(recording)); // no model makes one
        Assert.Contains("too short", Assert.Throws<ArgumentException>(() => Creation.Record("Anna", 2)).Message);
        Assert.Contains("too long", Assert.Throws<ArgumentException>(() => Creation.Record("Anna", 40)).Message);
        Assert.Equal(RecordedVoice.LongestName, Creation.Record(new string('a', 200), 9).Voice!.Length);

        var wish = Creation.SayAs("Hello.", recording);
        Assert.Equal((true, "Anna", RecordedVoice.ToRead, "zipvoice-distill"), (wish.IsInOwnVoice, wish.Voice, wish.Words, wish.Model));
        Assert.Equal([recording.Id], wish.Sources());
        Assert.Equal(wish, Creation.Wish(wish));
        Creation[] bad = [wish with { From = null }, wish with { From = recording.Id + " " + wish.Id }, wish with { From = "../x" }, wish with { Words = null }, wish with { Words = " ".PadLeft(3000) }, wish with { Voice = null }, wish with { Voice = " " }];
        Assert.All(bad, one => Assert.Null(Creation.Checked(one)));
        Assert.True(wish.Suits(recording));
        Assert.False(wish.Suits(Creation.Say("Hello.", NaturalVoice.Default))); // nor does speech that was made, or a picture
        Assert.False(wish.Suits(Creation.Bring("a.png", 10, 10)));
        Assert.False(wish.Suits(recording with { Prompt = "Other words" }));
        Assert.False(Creation.Draw("A fox", "flux2-klein", 512, 512).Suits(recording));
    }

    [Fact]
    public async Task The_window_is_told_why_a_voice_is_not_kept()
    {
        await using var rig = await ServerRig.StartAsync(Device);
        using var window = await rig.WindowAsync();
        window.DefaultRequestHeaders.Add("Origin", window.BaseAddress!.GetLeftPart(UriPartial.Authority));
        async Task<(HttpStatusCode, string)> SendAsync(byte[] file)
        {
            using var response = await window.PostAsync("/brain/made/voice?name=Anna", new ByteArrayContent(file));
            return (response.StatusCode, await response.Content.ReadAsStringAsync());
        }
        Assert.Equal((HttpStatusCode.Conflict, "Whisper tiny isn't on this device yet."), await SendAsync(FileOf(Tone)));
        var (status, why) = await SendAsync(FileOf(Tone[..NaturalVoice.Rate]));
        Assert.Equal((HttpStatusCode.BadRequest, "The recording is too short. Please read the whole text aloud."), (status, why));
        (status, why) = await SendAsync("no sound"u8.ToArray());
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.StartsWith("That is no sound", why);
        Assert.Empty((await rig.Workshop.LookAsync()).Made);
    }

    /// <summary>The whole way: the person reads, which is listened to; other words are refused; and what is made says the right words with the voice of that person.</summary>
    [ModelsFact]
    public async Task A_person_reads_a_few_words_and_the_device_speaks_with_that_voice()
    {
        var folder = Directory.CreateTempSubdirectory("brainspawn-voice-").FullName;
        try
        {
            await using var brain = new NativeBrain(ModelsFactAttribute.Folder!, output.WriteLine, Device);
            await using var workshop = new Workshop(brain, folder, output.WriteLine);
            async Task<float[]> ReadAsync(string text, string who)
            {
                var sound = new List<float>();
                await brain.SpeakAsync(text, NaturalVoice.Find(who)!, part => { sound.AddRange(part); return Task.CompletedTask; });
                return [.. sound];
            }
            var person = await ReadAsync(RecordedVoice.ToRead, "michael");
            var refused = await Assert.ThrowsAsync<ArgumentException>(async () => await workshop.KeepVoiceAsync(FileOf(await ReadAsync("Good morning. The bread is ready. Please call the children, and put the butter on the table.", "michael")), "Michael", default));
            output.WriteLine(refused.Message);
            Assert.Contains("bread", refused.Message);
            Assert.Empty((await workshop.LookAsync()).Made);

            var recording = await workshop.KeepVoiceAsync(FileOf(person), "Michael", default);
            Assert.Equal((Creation.Recording, "Michael", person.Length / (double)NaturalVoice.Rate), (recording.Kind, recording.Voice, recording.Seconds));
            Assert.Equal(recording, Assert.Single((await workshop.LookAsync()).Made));

            const string Text = "Mix the flour with the water and a little salt. Let the dough rest for half an hour, and clean the table while you wait. Then fold it four times, cover it with a cloth, and leave it in a warm place. "
                + "When it has grown to twice its size, put it into the oven. After forty minutes the bread is ready, and the whole house smells of it.";
            var wish = Creation.SayAs(Text, recording);
            var (steps, clock) = (new List<long>(), System.Diagnostics.Stopwatch.StartNew());
            workshop.Start(wish);
            for (var state = await workshop.LookAsync(); state.Making.Count > 0; state = await workshop.LookAsync())
            {
                Assert.Null(state.Making[0].State.Error);
                if (!steps.Contains(state.Making[0].State.Done)) steps.Add(state.Making[0].State.Done);
                await Task.Delay(50);
            }
            var made = (await workshop.LookAsync()).Made[0];
            var file = await File.ReadAllBytesAsync((await workshop.FileOfAsync(made.Id))!.Value.Path);
            var (sound, rate) = Wave.Read(file);
            var heard = await brain.HearAsync(sound, rate, "en");
            var wrong = SpokenTextCheck.WordErrorRate(Text, heard);
            var other = await ReadAsync("Mix the flour with the water and a little salt. Let the dough rest for half an hour.", "heart");
            var (his, its, hers) = (Pitch(person), Pitch(sound), Pitch(other));
            output.WriteLine($"{made.FileName}, {made.Seconds:0.0} s of sound after {clock.Elapsed.TotalSeconds:0} s of work, {wrong:P0} of the words wrong: {heard}");
            output.WriteLine($"pitch: the person {his:0} Hz, made with that voice {its:0} Hz, another voice {hers:0} Hz; steps {string.Join(", ", steps)}");
            Assert.InRange(wrong, 0, 0.1);
            Assert.InRange(Math.Abs(its - his), 0, Math.Abs(hers - his) / 3);
            Assert.Contains(steps, s => s > 0 && s < Text.Length); // there are two parts, and it is told after the first
            Assert.Equal(("Michael", recording.Id, sound.Length / (double)NaturalVoice.Rate), (made.Voice, made.From, made.Seconds));
            Assert.Equal(Wave.MadeByAi, file[^Wave.MadeByAi.Length..]);

            await workshop.DeleteAsync(recording.Id);
            var late = Creation.SayAs("Good night.", recording);
            workshop.Start(late);
            Making failed;
            while ((failed = Assert.Single((await workshop.LookAsync()).Making)).State.Error is null) await Task.Delay(20);
            Assert.Equal("The recording of this voice is no longer in the library.", failed.State.Error);
            Assert.Contains((await workshop.LookAsync()).Made, m => m.Id == made.Id); // what was made stays
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    /// <summary>The middle one of the pitches of all pieces with a voice, in hertz: the distance at which a piece is most like itself.</summary>
    static double Pitch(float[] sound)
    {
        const int Long = 960, Step = 480;
        var pitches = new List<double>();
        for (var at = 0; at + Long * 2 <= sound.Length; at += Step)
        {
            var piece = sound.AsSpan(at, Long * 2);
            var (best, lag, power) = (0.0, 0, 0.0);
            for (var i = 0; i < Long; i++) power += piece[i] * piece[i];
            if (power / Long < 1e-4) continue;
            for (var shift = NaturalVoice.Rate / 400; shift <= NaturalVoice.Rate / 60; shift++)
            {
                double both = 0, shifted = 0;
                for (var i = 0; i < Long; i++) { both += piece[i] * piece[i + shift]; shifted += piece[i + shift] * piece[i + shift]; }
                var like = both / Math.Sqrt(power * shifted + 1e-12);
                if (like > best + 0.02) (best, lag) = (like, shift); // of two that are about the same the shorter one: the longer is its double
            }
            if (best > 0.6) pitches.Add((double)NaturalVoice.Rate / lag);
        }
        pitches.Sort();
        return pitches[pitches.Count / 2];
    }
}
