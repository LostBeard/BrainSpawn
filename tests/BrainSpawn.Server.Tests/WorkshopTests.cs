using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using BrainSpawn.Brain;
using Xunit.Abstractions;

namespace BrainSpawn.Server.Tests;

/// <summary>Making things in the desktop app, and its library.</summary>
public sealed class WorkshopTests(ITestOutputHelper output)
{
    static readonly string? Device = Environment.GetEnvironmentVariable("BRAINSPAWN_DEVICE") is { Length: > 0 } name ? name : null;
    static readonly NaturalVoice George = NaturalVoice.Find("george")!;

    [Theory]
    [InlineData("Good morning! The bread is ready.", "Good morning The bread is ready")]
    [InlineData("It's a self-made \"cake\": 50% sugar", "It's a self-made cake 50 sugar")]
    [InlineData("../../../Windows/x.exe", "Windows x exe")]
    [InlineData("🎉", "Speech")]
    [InlineData("Mix the flour with the water and a little salt, and let it rest for half an hour.", "Mix the flour with the water and a little salt and let it")]
    public void A_file_is_called_by_its_first_words(string prompt, string words)
    {
        var wish = Creation.Say(prompt, NaturalVoice.Default);
        Assert.Equal($"{words} {wish.Id[..6]}.wav", wish.NameOfFile());
        Assert.NotNull(Creation.Checked(wish with { FileName = wish.NameOfFile() }));
    }

    [Fact]
    public void What_leads_out_of_the_folder_is_nothing_that_was_made()
    {
        var good = Creation.Say("Hello.", George) with { FileName = "Hello.wav" };
        Assert.Equal(good, Creation.Checked(good));
        Creation[] bad = [good with { FileName = "..\\Hello.wav" }, good with { FileName = "a/Hello.wav" }, good with { FileName = "C:\\Hello.wav" }, good with { FileName = "Hello.exe" }, good with { Id = "../x" },
            good with { Kind = "virus" }, good with { Prompt = " " }, good with { Voice = "nobody" }, good with { Prompt = new string('a', Creation.LongestPrompt + 1) }];
        Assert.All(bad, one => Assert.Null(Creation.Checked(one)));
    }

    /// <summary>Through the window's own routes: without the voices it says so, and what lies in the library can be heard, in pieces too, and deleted.</summary>
    [Fact]
    public async Task The_window_sees_what_was_made_and_why_something_was_not()
    {
        await using var rig = await ServerRig.StartAsync(Device);
        using var window = await rig.WindowAsync();
        window.DefaultRequestHeaders.Add("Origin", window.BaseAddress!.GetLeftPart(UriPartial.Authority));
        async Task<WorkshopState> LookAsync() => (await window.GetFromJsonAsync("/brain/made", BrainJson.Default.WorkshopState))!;
        async Task<HttpStatusCode> StatusAsync(Task<HttpResponseMessage> asked) { using var response = await asked; return response.StatusCode; }
        Assert.Equivalent(new WorkshopState([], []), await LookAsync());

        var wish = Creation.Say("Hello.", George);
        Assert.Equal(HttpStatusCode.Accepted, await StatusAsync(window.PostAsJsonAsync("/brain/made", wish, BrainJson.Default.Creation)));
        Making failed;
        while ((failed = Assert.Single((await LookAsync()).Making)).State.Error is null) await Task.Delay(50);
        Assert.Equal((wish.Id, "Kokoro isn't on this device yet."), (failed.What.Id, failed.State.Error));
        Assert.Equal(HttpStatusCode.NoContent, await StatusAsync(window.DeleteAsync("/brain/made/work?id=" + wish.Id)));
        Assert.Empty((await LookAsync()).Making);
        Assert.Empty(Directory.EnumerateFiles(rig.Workshop.Folder)); // nothing half made is left
        Assert.False((await window.PostAsJsonAsync("/brain/made", wish with { Voice = "nobody" }, BrainJson.Default.Creation)).IsSuccessStatusCode);

        var sound = Wave.Short([.. Enumerable.Range(0, NaturalVoice.Rate).Select(i => MathF.Sin(i * .1f) / 2)]);
        byte[] file = [.. Wave.Header(sound.Length), .. sound];
        var (older, newer) = (wish with { FileName = "Hello.wav", Bytes = file.Length, Seconds = 1 }, Creation.Say("Good night.", George) with { FileName = "Good night.wav", At = wish.At.AddMinutes(1) });
        Directory.CreateDirectory(Path.Combine(rig.Workshop.Folder, "about"));
        foreach (var one in new[] { older, newer })
        {
            await File.WriteAllBytesAsync(Path.Combine(rig.Workshop.Folder, one.FileName!), file);
            await File.WriteAllTextAsync(Path.Combine(rig.Workshop.Folder, "about", one.Id + ".json"), JsonSerializer.Serialize(one, BrainJson.Default.Creation));
        }
        Assert.Equal([newer, older], (await LookAsync()).Made);
        Assert.Equal(file, await window.GetByteArrayAsync("/brain/made/file?id=" + older.Id));
        using var piece = await window.SendAsync(new(HttpMethod.Get, "/brain/made/file?id=" + older.Id) { Headers = { Range = new RangeHeaderValue(100, 199) } });
        Assert.Equal((HttpStatusCode.PartialContent, "audio/wav"), (piece.StatusCode, piece.Content.Headers.ContentType?.MediaType));
        Assert.Equal(file[100..200], await piece.Content.ReadAsByteArrayAsync());
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(window.GetAsync("/brain/made/file?id=../settings")));

        File.Delete(Path.Combine(rig.Workshop.Folder, newer.FileName!)); // by the user, in the folder
        Assert.Equal([older], (await LookAsync()).Made);
        Assert.Equal(HttpStatusCode.NoContent, await StatusAsync(window.DeleteAsync("/brain/made?id=" + older.Id)));
        Assert.Empty((await LookAsync()).Made);
        Assert.Empty(Directory.EnumerateFiles(rig.Workshop.Folder));

        using var stranger = new HttpClient { BaseAddress = window.BaseAddress };
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(stranger.GetAsync("/brain/made")));
    }

    /// <summary>Two texts one after the other, and a third one that is stopped. Whisper writes down what the files say.</summary>
    [ModelsFact]
    public async Task Texts_become_sound_files_one_after_the_other()
    {
        var folder = Directory.CreateTempSubdirectory("brainspawn-made-").FullName;
        try
        {
            await using var brain = new NativeBrain(ModelsFactAttribute.Folder!, output.WriteLine, Device);
            Creation first = Creation.Say("Good morning. The bread is ready. Please call the children, and put the butter on the table before it gets cold.", George), second = Creation.Say("Good night.", NaturalVoice.Default), third = Creation.Say("Nobody hears this.", George);
            await using (var workshop = new Workshop(brain, folder, output.WriteLine))
            {
                foreach (var wish in new[] { first, second, third }) workshop.Start(wish);
                var state = await workshop.LookAsync();
                Assert.Equal([first.Id, second.Id, third.Id], state.Making.Select(m => m.What.Id));
                Assert.True(state.Making[1].State.Waiting && state.Making[2].State.Waiting);
                await workshop.StopAsync(third.Id);
                var steps = new List<long>();
                for (; state.Making.Count > 0; state = await workshop.LookAsync())
                {
                    Assert.All(state.Making, m => Assert.Null(m.State.Error));
                    if (state.Making[0] is { State.Done: > 0 } half && half.What.Id == first.Id && !steps.Contains(half.State.Done)) steps.Add(half.State.Done);
                    await Task.Delay(50);
                }
                Assert.NotEmpty(steps); // it was told before it was done
                Assert.Equal([second.Id, first.Id], state.Made.Select(m => m.Id));

                workshop.Start(third);
                while (!(await workshop.LookAsync()).Making.Exists(m => !m.State.Waiting)) await Task.Delay(20);
                await workshop.StopAsync(third.Id);
                Assert.Empty((await workshop.LookAsync()).Making);
            }
            await using var again = new Workshop(brain, folder, output.WriteLine);
            var made = (await again.LookAsync()).Made;
            Assert.Equal([second.Id, first.Id], made.Select(m => m.Id));
            Assert.Equal(2, Directory.GetFiles(folder).Length); // the names tell which is which, and nothing half made is left
            Assert.Contains(Directory.GetFiles(folder), f => Path.GetFileName(f).StartsWith("Good morning The bread is ready"));
            foreach (var one in made)
            {
                var file = await File.ReadAllBytesAsync((await again.FileOfAsync(one.Id))!.Value.Path);
                var (sound, samples) = (Wave.Read(file).Sound, file.Length - 44 - Wave.MadeByAi.Length);
                Assert.Equal(("RIFF", file.Length - 8, "data", samples), (Encoding.ASCII.GetString(file, 0, 4), BitConverter.ToInt32(file, 4), Encoding.ASCII.GetString(file, 36, 4), BitConverter.ToInt32(file, 40)));
                Assert.Equal((file.Length, samples / 48_000.0, samples / 2), (one.Bytes, one.Seconds, sound.Length));
                Assert.Equal(Wave.MadeByAi, file[^Wave.MadeByAi.Length..]);
                var heard = await brain.HearAsync(sound, NaturalVoice.Rate, "en");
                output.WriteLine($"{one.FileName}, {one.Seconds:0.0} s: {heard}");
                // The tiny model mishears a little, and not the same on every chip: on the processor "and put" is "input" each time (2027-01-01). Nothing may be missing, though.
                var (meant, got) = (Words(one.Prompt).Split(' '), Words(heard).Split(' '));
                Assert.True(Apart(meant, got) <= Math.Max(0, meant.Length / 8), $"{one.Prompt} -> {heard}");
                Assert.Equal((meant[0], meant[^1]), (got[0], got[^1]));
            }
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    /// <summary>How many words have to be changed, added or left out to come from one to the other.</summary>
    static int Apart(string[] one, string[] other)
    {
        var row = Enumerable.Range(0, other.Length + 1).ToArray();
        for (var i = 1; i <= one.Length; i++)
        {
            var corner = row[0];
            row[0] = i;
            for (var k = 1; k <= other.Length; k++) (corner, row[k]) = (row[k], Math.Min(Math.Min(row[k], row[k - 1]) + 1, corner + (one[i - 1] == other[k - 1] ? 0 : 1)));
        }
        return row[^1];
    }

    static string Words(string text) => string.Join(' ', text.ToLowerInvariant().Split([' ', '.', ',', '!', '?', '-'], StringSplitOptions.RemoveEmptyEntries));
}
