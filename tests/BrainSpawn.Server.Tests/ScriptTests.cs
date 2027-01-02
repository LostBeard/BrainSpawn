using System.Net.Http.Json;
using System.Text.Json;
using BrainSpawn.Brain;
using Xunit.Abstractions;

namespace BrainSpawn.Server.Tests;

/// <summary>A conversation is spoken with a voice for each person. With the real model, Whisper listens to it and writes it down.</summary>
public sealed class ScriptTests(ITestOutputHelper output)
{
    const string Ann = "kokoro:af_bella", Ben = "kokoro:am_michael", Narrator = "kokoro:bf_emma";
    static readonly Role[] Cast = [new("Ann", Ann), new("Ben", Ben)];

    [Fact]
    public void Each_line_belongs_to_somebody()
    {
        const string Text = "It was a cold evening.\nNobody spoke.\n\nAnn: Is the bread ready?\n**Ben:** Almost.\nFive more minutes.\n\nHe looked at the clock. It was 10:30.\n\n- BEN : Now!\r\nNote: it was hot.\nAnn:\n\nThank you.";
        Assert.Equal([
            new("It was a cold evening.\nNobody spoke.", Narrator), new("Is the bread ready?", Ann), new("Almost.\nFive more minutes.", Ben),
            new("He looked at the clock. It was 10:30.", Narrator), new("Now!\nNote: it was hot.", Ben), new SpokenLine("Thank you.", Ann)], Script.Lines(Text, Cast, Narrator));
        Assert.Equal([("Ann", 2), ("Ben", 2), ("Note", 1)], Script.Names(Text));
        Assert.Empty(Script.Names("Look at https://example.com: it's new.\nhttps://example.com\n10:30 we left.\nI said to my old friend: go.\n: nothing"));
        Assert.Equal([("Dr. O'Neil", 1), ("Жанна", 1), ("Speaker 1", 1)], Script.Names("Dr. O'Neil: Hello.\nЖанна: Привет.\n**Speaker 1**: Hi."));
        Assert.Equal(Script.MostRoles, Script.Names(string.Join('\n', Enumerable.Range(1, 30).Select(i => $"Guest {i}: Hi."))).Count);
    }

    [Fact]
    public void Everybody_gets_another_voice()
    {
        var cast = Script.Suggest(Enumerable.Range(1, Script.MostRoles).Select(i => $"Guest {i}"), NaturalVoice.Default.Id);
        Assert.Equal(Script.MostRoles, cast.Select(r => r.Voice).Distinct().Count());
        Assert.DoesNotContain(cast, r => r.Voice == NaturalVoice.Default.Id);
        Assert.NotEqual(cast[0].Voice["kokoro:".Length + 1], cast[1].Voice["kokoro:".Length + 1]); // a woman and a man
        Assert.True(Script.IsCast(cast, []));
    }

    [Fact]
    public void Only_a_cast_that_can_speak_is_taken()
    {
        var narrator = NaturalVoice.Find(Narrator)!;
        var good = Creation.Say("Ann: Hi.\nBen: Hello.", narrator, Cast);
        Assert.NotNull(Creation.Checked(good));
        var again = JsonSerializer.Deserialize(JsonSerializer.Serialize(good, BrainJson.Default.Creation), BrainJson.Default.Creation)!;
        Assert.Equal(Cast, again.Cast);
        Assert.Equal([new("Hi.", Ann), new SpokenLine("Hello.", Ben)], again.Lines());
        Role[][] bad = [[], [new("Ann", "nobody")], [new("Ann", Ann), new("ann", Ben)], [new("", Ann)], [new(new string('a', 99), Ann)], [.. Enumerable.Range(0, 13).Select(i => new Role($"G{i}", Ann))]];
        Assert.All(bad, cast => Assert.Null(Creation.Checked(good with { Cast = cast })));
        Assert.Null(Creation.Checked(Creation.Draw("A teapot", "sd-turbo", 512, 512) with { Cast = Cast }));
        Assert.Contains("nothing to say", Assert.Throws<ArgumentException>(() => Creation.Say("Ann:\nBen: ", narrator, Cast)).Message);
        Assert.Equal("Ann: Hi.", Assert.Single(Creation.Say("Ann: Hi.", narrator).Lines()).Text); // without a cast everything is said
    }

    /// <summary>People who were recorded can talk with natural voices. A recording that is not heard is not used.</summary>
    [Fact]
    public void Recorded_people_can_be_in_it()
    {
        var (anna, max) = (Creation.Record("Anna", 9) with { FileName = "a.wav" }, Creation.Record("Max", 9) with { FileName = "m.wav" });
        const string Text = "Ann: Hi.\nBen: Hello.";
        var wish = Creation.Say(Text, max.Id, [new("Ann", anna.Id), new("Ben", Ben)], [max, anna]);
        Assert.Equal((anna.Id, RecordedVoice.ToRead, NaturalVoice.Default.Id), (wish.From, wish.Words, wish.Voice));
        Assert.Equal(["zipvoice-distill", ModelCatalogue.ForSpeaking.Name], wish.Models());
        Assert.NotNull(Creation.Checked(JsonSerializer.Deserialize(JsonSerializer.Serialize(wish, BrainJson.Default.Creation), BrainJson.Default.Creation)));
        Assert.True(wish.Suits(anna));
        Assert.Equal([new("Hi.", anna.Id), new SpokenLine("Hello.", Ben)], wish.Lines());
        var all = Creation.Say("It was late.\n\n" + Text, max.Id, [new("Ann", anna.Id), new("Ben", anna.Id)], [max, anna]);
        Assert.Equal((max.Id, 2), (all.Voice, all.Sources().Count));
        Assert.Equal(["zipvoice-distill"], all.Models());
        Assert.NotNull(Creation.Checked(all));
        Assert.All(new[] { wish with { From = null }, wish with { From = max.Id }, wish with { Words = null }, wish with { Voice = max.Id }, wish with { Model = ModelCatalogue.ForSpeaking.Name } }, bad => Assert.Null(Creation.Checked(bad)));
        Assert.Equal((null, ModelCatalogue.ForSpeaking.Name), (Creation.Say(Text, Narrator, Cast, [max, anna]).From, Creation.Say(Text, Narrator, Cast, [max, anna]).Model));
        Assert.Contains("different versions", Assert.Throws<ArgumentException>(() => Creation.Say(Text, Narrator, [new("Ann", anna.Id), new("Ben", max.Id)], [anna, max with { Prompt = "Other words." }])).Message);
    }

    [Fact]
    public void What_a_model_wrote_is_left_without_what_nobody_can_say() =>
        Assert.Equal("Ann: Hello (again), Ben.\nBen: Good to see you.\n\nAnn: Well, yes.\nBen: Yes!",
            Script.Clean("---\n**Ann:** (laughs) Hello (again), Ben.\n**Ben:** Good to see you.\n\n***\nAnn: Well, [music] yes.\nBen: *smiles* Yes!\n---"));

    /// <summary>Even the smallest model writes one that can be said with two voices.</summary>
    [ModelsFact]
    public async Task A_chat_model_writes_a_conversation()
    {
        await using var brain = new NativeBrain(ModelsFactAttribute.Folder!, output.WriteLine, Environment.GetEnvironmentVariable("BRAINSPAWN_DEVICE") is { Length: > 0 } chip ? chip : null, () => []) { LongestChat = 4096 };
        await using var api = await ApiServer.StartAsync(brain, ApiTests.FreePort());
        using var http = new HttpClient { BaseAddress = new Uri(api.Address) };
        foreach (var topic in (string[])["Why bread rises", "A weekend in Oslo with children"])
        {
            using var answer = await http.PostAsJsonAsync("/api/chat", new { model = "qwen3:0.6b-q8_0", stream = false, think = false, messages = Script.Ask(topic, 12).Select(m => new { role = m.Role, content = m.Content }), options = new { num_predict = Script.LongestAnswer(12), temperature = 0.7 } });
            var said = (await answer.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("message").GetProperty("content").GetString()!;
            var text = Script.Clean(said);
            output.WriteLine($"{topic}:\n{said}\n");
            var names = Script.Names(text);
            Assert.True(names.Take(2).Select(n => n.Name).Order().SequenceEqual(["Ann", "Ben"]) && names.Take(2).All(n => n.Lines > 2), string.Join(", ", names));
        }
    }

    [ModelsFact]
    public async Task A_conversation_is_said_without_the_names_and_with_different_voices()
    {
        await using var brain = new NativeBrain(ModelsFactAttribute.Folder!, output.WriteLine, Environment.GetEnvironmentVariable("BRAINSPAWN_DEVICE") is { Length: > 0 } chip ? chip : null);
        async Task<(float[] Sound, int Rate, Creation Made)> MakeAsync(string text, IReadOnlyList<Role> cast)
        {
            using var file = new MemoryStream();
            var (done, total) = (0L, 0L);
            var made = await new NativeMaker(brain).MakeAsync(Creation.Say(text, NaturalVoice.Find(Narrator)!, cast), [], piece => { file.Write(((Bytes)piece).Data); return Task.CompletedTask; }, (d, t, _) => (done, total) = (d, t), default);
            Assert.Equal(total, done);
            file.Position = 0;
            file.Write(made.Start!);
            var (sound, rate) = Wave.Read(file.ToArray());
            Assert.Equal(made.What.Seconds, (double)sound.Length / rate, 0.01);
            if (Environment.GetEnvironmentVariable("BRAINSPAWN_SHOTS") is { Length: > 0 } shots) await File.WriteAllBytesAsync(Path.Combine(shots, $"script-{cast[0].Voice.Split(':')[1]}.wav"), file.ToArray());
            return (sound, rate, made.What);
        }

        var (said, rate, made) = await MakeAsync("The kitchen was quiet.\n\nAnn: Is the bread ready?\nBen: Give it five more minutes.\nAnn: Then I will lay the table.", Cast);
        var heard = (await brain.HearAsync(said, rate, "en")).ToLowerInvariant();
        output.WriteLine($"{made.Seconds:0.0} s: {heard}");
        foreach (var word in (string[])["kitchen", "quiet", "bread", "minutes", "table"]) Assert.Contains(word, heard);
        foreach (var name in (string[])["ann", "ben"]) Assert.DoesNotContain(name, heard.Split([' ', ',', '.', '?', '!']));

        // The same words by a woman and by a man: a man's voice is lower.
        const string Line = "Ann: We are going home now.";
        var (high, low) = (Pitch(await MakeAsync(Line, [new("Ann", Ann)])), Pitch(await MakeAsync(Line, [new("Ann", Ben)])));
        output.WriteLine($"{high:0} Hz and {low:0} Hz");
        Assert.True(low < high * 0.8, $"{high:0} Hz and {low:0} Hz");
    }

    /// <summary>Somebody who was recorded (here a natural voice is that person) talks with a natural voice, and both are in one file.</summary>
    [ModelsFact]
    public async Task A_recorded_person_talks_with_a_natural_voice()
    {
        await using var brain = new NativeBrain(ModelsFactAttribute.Folder!, output.WriteLine, Environment.GetEnvironmentVariable("BRAINSPAWN_DEVICE") is { Length: > 0 } chip ? chip : null);
        var person = new List<float>();
        await brain.SpeakAsync(RecordedVoice.ToRead, NaturalVoice.Find(Ben)!, part => { person.AddRange(part); return Task.CompletedTask; });
        byte[] recorded = [.. Wave.Header(person.Count * 4L, floats: true), .. System.Runtime.InteropServices.MemoryMarshal.AsBytes(person.ToArray().AsSpan())];
        var max = Creation.Record("Max", person.Count / (double)NaturalVoice.Rate) with { FileName = "max.wav" };
        async Task<(float[] Sound, int Rate, Creation Made)> MakeAsync(string text)
        {
            var wish = Creation.Wish(Creation.Say(text, Narrator, [new("Ann", Ann), new("Ben", max.Id)], [max]));
            using var file = new MemoryStream();
            var (done, total) = (0L, 0L);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var made = await new NativeMaker(brain).MakeAsync(wish, wish.Sources().Count > 0 ? [new Bytes(recorded)] : [], piece => { file.Write(((Bytes)piece).Data); return Task.CompletedTask; }, (d, t, _) => (done, total) = (d, t), default);
            Assert.Equal(total, done);
            file.Position = 0;
            file.Write(made.Start!);
            if (Environment.GetEnvironmentVariable("BRAINSPAWN_SHOTS") is { Length: > 0 } shots) await File.WriteAllBytesAsync(Path.Combine(shots, $"script-recorded-{text.Length}.wav"), file.ToArray());
            var (sound, rate) = Wave.Read(file.ToArray());
            output.WriteLine($"{made.What.Seconds:0.0} s of sound after {clock.Elapsed.TotalSeconds:0} s");
            return (sound, rate, made.What);
        }

        var (said, rate, _) = await MakeAsync("Ann: Is the bread ready?\nBen: Give it five more minutes, and then we can eat.\nAnn: Then I will lay the table.\nBen: Please bring the butter as well.");
        var heard = (await brain.HearAsync(said, rate, "en")).ToLowerInvariant();
        output.WriteLine(heard);
        foreach (var word in (string[])["bread", "minutes", "table", "butter"]) Assert.Contains(word, heard);
        var (his, its, hers) = (Pitch((person.ToArray(), NaturalVoice.Rate, max)), Pitch(await MakeAsync("Ben: We are going home now, and it is getting dark.")), Pitch(await MakeAsync("Ann: We are going home now, and it is getting dark.")));
        output.WriteLine($"the person {his:0} Hz, Ben with that voice {its:0} Hz, Ann {hers:0} Hz");
        Assert.InRange(Math.Abs(its - his), 0, Math.Abs(hers - his) / 3);
    }

    /// <summary>In Hz, the middle one of all pieces with a clear tone: where the sound repeats itself best.</summary>
    static double Pitch((float[] Sound, int Rate, Creation _) of)
    {
        var (sound, rate) = (of.Sound, of.Rate);
        var (size, found) = (rate / 20, new List<double>());
        for (var at = 0; at + size + rate / 70 < sound.Length; at += size)
        {
            var own = 0.0;
            for (var i = 0; i < size; i++) own += sound[at + i] * sound[at + i];
            if (own / size < 1e-3) continue; // silence
            var (best, lag) = (0.0, 0);
            for (var shift = rate / 350; shift < rate / 70; shift++)
            {
                double both = 0, other = 0;
                for (var i = 0; i < size; i++) { both += sound[at + i] * sound[at + i + shift]; other += sound[at + i + shift] * sound[at + i + shift]; }
                if (both / Math.Sqrt(own * other + 1e-9) is var like && like > best * 1.05) (best, lag) = (like, shift);
            }
            if (best > 0.7) found.Add((double)rate / lag);
        }
        found.Sort();
        return found[found.Count / 2];
    }
}
