using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using BrainSpawn.Brain;
using Xunit.Abstractions;

namespace BrainSpawn.Server.Tests;

/// <summary>
/// The native engine behind the server, with a real 1 MB model from Hugging Face. It runs on the best device of the machine; BRAINSPAWN_DEVICE
/// (cuda, opencl or cpu) picks another.
/// </summary>
public sealed class BrainTests(ITestOutputHelper output)
{
    const string Toy = "tinystories:260k";
    static readonly string? Device = Environment.GetEnvironmentVariable("BRAINSPAWN_DEVICE") is { Length: > 0 } name ? name : null;

    static HttpRequestMessage Ask(HttpClient window, string model, int tokens = 60) => new(HttpMethod.Post, "/brain/ai/api/chat")
    {
        Headers = { { "Origin", window.BaseAddress!.GetLeftPart(UriPartial.Authority) } },
        Content = new StringContent(JsonSerializer.Serialize(new { model, messages = new[] { new { role = "user", content = "Tell me about a dog" } }, options = new { num_predict = tokens } }), Encoding.UTF8, "application/json"),
    };

    [Fact]
    public async Task A_model_is_downloaded_answers_piece_by_piece_and_can_be_deleted()
    {
        await using var rig = await ServerRig.StartAsync(Device);
        using var window = await rig.WindowAsync();
        var before = (await window.GetFromJsonAsync("/brain/models", BrainJson.Default.BrainState))!;
        output.WriteLine($"{before.Device}, large: {before.Large}");
        Assert.All(before.Models, m => Assert.False(m.Complete));

        using var response = await window.SendAsync(Ask(window, Toy), HttpCompletionOption.ResponseHeadersRead);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync());
        var (text, pieces, done) = ("", 0, false);
        while (await reader.ReadLineAsync() is { } line)
        {
            using var frame = JsonDocument.Parse(line);
            Assert.False(frame.RootElement.TryGetProperty("error", out var error), error.ToString());
            text += frame.RootElement.GetProperty("message").GetProperty("content").GetString();
            pieces++;
            done = frame.RootElement.GetProperty("done").GetBoolean();
        }
        output.WriteLine($"{pieces} pieces: {text}");
        Assert.True(done);
        Assert.InRange(pieces, 10, 70);
        Assert.True(text.Length > 40, text);

        var after = (await window.GetFromJsonAsync("/brain/models", BrainJson.Default.BrainState))!.Models.Single(m => m.Name == Toy);
        Assert.True(after.Complete);
        Assert.Equal(ModelCatalogue.Find(Toy)!.Bytes, after.Bytes);
        using var delete = new HttpRequestMessage(HttpMethod.Delete, $"/brain/models?name={Uri.EscapeDataString(Toy)}") { Headers = { { "Origin", rig.Server.Address } } };
        Assert.Equal(HttpStatusCode.NoContent, (await window.SendAsync(delete)).StatusCode);
        Assert.Equal(0, (await window.GetFromJsonAsync("/brain/models", BrainJson.Default.BrainState))!.Models.Single(m => m.Name == Toy).Bytes);
        Assert.DoesNotContain(Directory.EnumerateFiles(rig.DataPath, "*", SearchOption.AllDirectories), f => new FileInfo(f).Length > 100_000);
    }

    /// <summary>The first two rows are measured: on a GeForce 940MX (2 GB) Qwen3 0.6B ran with 8,192 tokens, and with 10,240 there was no memory left.</summary>
    [Theory]
    [InlineData("qwen3:0.6b-q8_0", 1.825, 32768, 8192)]
    [InlineData("qwen3:0.6b-q8_0", 1.5, 32768, 4096)]
    [InlineData("qwen3:0.6b-q8_0", 5.6, 32768, 32768)]
    [InlineData("qwen3:0.6b-q8_0", 5.6, 8192, 8192)]
    [InlineData("qwen3:4b-q4_k_m", 5.6, 32768, 16384)]
    [InlineData("smollm2:360m-instruct-q8_0", 5.6, 32768, 8192)] // it was made for no more
    [InlineData("qwen3:4b-q4_k_m", 1.5, 32768, 4096)]            // too large for the chip in any case
    [InlineData(Toy, 5.6, 32768, 2048)]
    [InlineData(Toy, 5.6, 512, 512)]
    public void A_chat_gets_as_long_as_the_memory_allows(string model, double gigabytes, int most, int expected) =>
        Assert.Equal(expected, ModelCatalogue.Find(model)!.ChatWithin((long)(gigabytes * 1e9), most));

    [Fact]
    public async Task Another_longest_chat_counts_from_the_next_answer_and_breaks_none()
    {
        await using var rig = await ServerRig.StartAsync(Device);
        using var window = await rig.WindowAsync();
        async Task<int> LengthAsync() => (await window.GetFromJsonAsync<JsonElement>("/brain/ai/api/ps")).GetProperty("models")[0].GetProperty("context_length").GetInt32();
        async Task<int> SaidAsync() => (await window.GetFromJsonAsync("/brain/models", BrainJson.Default.BrainState))!.Models.Single(m => m.Name == Toy).Chat;

        using var response = await window.SendAsync(Ask(window, Toy, tokens: 300), HttpCompletionOption.ResponseHeadersRead);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync());
        Assert.NotNull(await reader.ReadLineAsync());
        rig.Brain.LongestChat = 512; // in the middle of an answer
        Assert.Equal(2048, await LengthAsync());
        var last = "";
        while (await reader.ReadLineAsync() is { } line) last = line;
        Assert.Contains("\"done\":true", last);

        using (var next = await window.SendAsync(Ask(window, Toy, tokens: 5))) Assert.Contains("\"done\":true", await next.Content.ReadAsStringAsync());
        Assert.Equal((512, 512), (await LengthAsync(), await SaidAsync()));
        rig.Brain.LongestChat = 0;
        using (var again = await window.SendAsync(Ask(window, Toy, tokens: 5))) Assert.Contains("\"done\":true", await again.Content.ReadAsStringAsync());
        Assert.Equal((2048, 2048), (await LengthAsync(), await SaidAsync()));
    }

    [Fact]
    public async Task What_is_chosen_for_one_model_counts_from_its_next_answer_and_is_kept()
    {
        await using var rig = await ServerRig.StartAsync(Device);
        using var window = await rig.WindowAsync();
        async Task<ModelState> StateAsync() => (await window.GetFromJsonAsync("/brain/models", BrainJson.Default.BrainState))!.Models.Single(m => m.Name == Toy);
        async Task AnswerAsync() { using var answer = await window.SendAsync(Ask(window, Toy, tokens: 5)); Assert.Contains("\"done\":true", await answer.Content.ReadAsStringAsync()); }
        async Task<string> ChooseAsync(string name, ModelChoice choice)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"/brain/models/choice?name={Uri.EscapeDataString(name)}")
            {
                Headers = { { "Origin", window.BaseAddress!.GetLeftPart(UriPartial.Authority) } },
                Content = JsonContent.Create(choice, BrainJson.Default.ModelChoice),
            };
            using var answer = await window.SendAsync(request);
            return $"{(int)answer.StatusCode} {await answer.Content.ReadAsStringAsync()}".TrimEnd();
        }

        Assert.True(await StateAsync() is { Choice: null, Run: null, Chat: 2048 });
        await AnswerAsync();
        output.WriteLine($"automatic: {(await StateAsync()).Run}");
        Assert.True(await StateAsync() is { Run: { Chat: 2048, KvBits: 16, Drafts: false, ExpertBytes: 0, FromFile: false } });

        var choice = new ModelChoice(1024, 32, 2_000_000_000, true);
        Assert.Equal("204", await ChooseAsync(Toy, choice));
        Assert.True(await StateAsync() is { Chat: 1024, Run.Chat: 2048 } waiting && waiting.Choice == choice); // the loaded one is as it was until the next answer
        await AnswerAsync();
        output.WriteLine($"chosen: {(await StateAsync()).Run}");
        Assert.True(await StateAsync() is { Run: { Chat: 1024, KvBits: 32, Drafts: false, ExpertBytes: 0 } }); // it has no experts and was not made to guess ahead
        Assert.Equal(choice, new DataFolder(rig.Data.Path).Settings.Models[Toy]);

        Assert.StartsWith("400 A chat needs", await ChooseAsync(Toy, new(Chat: 3)));
        Assert.StartsWith("400 The memory for the chat", await ChooseAsync(Toy, new(KvBits: 4)));
        Assert.StartsWith("400 There is no chat model", await ChooseAsync("nobody:1b", new(Chat: 4096)));
        Assert.Equal(choice, (await StateAsync()).Choice);

        Assert.Equal("204", await ChooseAsync(Toy, new(KvBits: 8)));
        await AnswerAsync();
        output.WriteLine($"8 bits: {(await StateAsync()).Run}");
        Assert.True(await StateAsync() is { Choice.KvBits: 8, Run: { Chat: 2048, KvBits: 16 } }); // this one can't, and what it runs with says so

        Assert.Equal("204", await ChooseAsync(Toy, ModelChoice.Automatic));
        await AnswerAsync();
        Assert.True(await StateAsync() is { Choice: null, Run: { Chat: 2048, KvBits: 16 } });
        Assert.Empty(new DataFolder(rig.Data.Path).Settings.Models);
    }

    [Fact]
    public async Task A_model_without_room_for_its_chat_answers_with_a_shorter_one_and_says_so()
    {
        await using var rig = await ServerRig.StartAsync(Device);
        using var window = await rig.WindowAsync();
        async Task<ModelState> StateAsync() => (await window.GetFromJsonAsync("/brain/models", BrainJson.Default.BrainState))!.Models.Single(m => m.Name == Toy);
        async Task<string> AnswerAsync() { using var answer = await window.SendAsync(Ask(window, Toy, tokens: 5)); return $"{(int)answer.StatusCode} {await answer.Content.ReadAsStringAsync()}"; }

        rig.Brain.HasRoom = chat => chat <= 1024;
        var said = await AnswerAsync();
        Assert.StartsWith("200 ", said);
        Assert.Contains("\"done\":true", said);
        Assert.True(await StateAsync() is { Chat: 1024, NoRoomFor: 2048, Complete: true });
        Assert.Equal(1024, (await window.GetFromJsonAsync<JsonElement>("/brain/ai/api/ps")).GetProperty("models")[0].GetProperty("context_length").GetInt32());

        rig.Brain.HasRoom = null;
        Assert.True(await rig.Brain.FreeAsync()); // a game was closed, for example: it may have its whole chat again
        Assert.StartsWith("200 ", await AnswerAsync());
        Assert.True(await StateAsync() is { Chat: 2048, NoRoomFor: 0 });

        rig.Brain.HasRoom = _ => false; // now even the shortest has none
        Assert.True(await rig.Brain.FreeAsync());
        said = await AnswerAsync();
        Assert.DoesNotContain("\"done\":true", said);
        Assert.Contains("needs more memory than", said);
    }

    /// <summary>
    /// On a computer without a graphics chip only the processor is there. The way back to the first one matters: an older NVIDIA driver has stopped working before, after the
    /// Intel one was started again and again.
    /// </summary>
    [Fact]
    public async Task Every_chip_of_this_computer_answers_and_the_choice_changes_while_it_runs()
    {
        await using var rig = await ServerRig.StartAsync();
        using var window = await rig.WindowAsync();
        var chips = rig.Brain.Chips;
        output.WriteLine(string.Join(", ", chips));
        Assert.Equal(chips.Distinct(), chips);
        Assert.Equal((chips[0], "the processor"), (rig.Brain.ChipInUse, chips[^1]));
        // Back to the first one at the end. With one chip there is nothing to change to, so the engine does not start again (GitHub's machines have the processor only).
        foreach (var chip in chips.Count > 1 ? chips.Concat(chips.Take(1)) : chips)
        {
            rig.Brain.ChosenChip = chip;
            lock (rig.Log) rig.Log.Clear();
            using (var response = await window.SendAsync(Ask(window, Toy, tokens: 20))) Assert.Contains("\"eval_count\":20", await response.Content.ReadAsStringAsync());
            lock (rig.Log) Assert.Contains(rig.Log, line => line.StartsWith($"the engine runs on {chip}, ", StringComparison.Ordinal) && !line.Contains("with 0.0 GB")); // and none may be filled to the brim
            Assert.Equal(chip, (await window.GetFromJsonAsync("/brain/models", BrainJson.Default.BrainState))!.Device);
        }

        rig.Brain.ChosenChip = "Voodoo 3 (Glide)"; // taken out since
        using (var response = await window.SendAsync(Ask(window, Toy, tokens: 5))) Assert.Contains("\"done\":true", await response.Content.ReadAsStringAsync());
        Assert.Equal(chips[0], rig.Brain.ChipInUse);
        lock (rig.Log) Assert.Contains("Voodoo 3 (Glide) is not there, so the best of the others is used", rig.Log);
    }

    [Fact]
    public async Task The_engine_needs_the_key_and_knows_its_models()
    {
        await using var rig = await ServerRig.StartAsync(Device);
        using var stranger = new HttpClient { BaseAddress = new Uri(rig.Server.Address) };
        Assert.Equal(HttpStatusCode.Unauthorized, (await stranger.GetAsync("/brain/models")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await stranger.SendAsync(Ask(stranger, Toy))).StatusCode);
        using var window = await rig.WindowAsync();
        var foreign = Ask(window, Toy);
        foreign.Headers.Remove("Origin");
        foreign.Headers.Add("Origin", "https://example.org");
        Assert.Equal(HttpStatusCode.Forbidden, (await window.SendAsync(foreign)).StatusCode);
        var unknown = await window.SendAsync(Ask(window, "no-such-model"));
        Assert.True(unknown.StatusCode == HttpStatusCode.NotFound, $"{unknown.StatusCode}: {await unknown.Content.ReadAsStringAsync()}");
        Assert.Equal(HttpStatusCode.NotFound, (await window.GetAsync("/brain/ai/no/such/route")).StatusCode);
    }
}
