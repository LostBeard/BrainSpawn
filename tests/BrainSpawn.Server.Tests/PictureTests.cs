using System.Buffers.Binary;
using System.ClientModel;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using BrainSpawn.Brain;
using BrainSpawn.TestTools;
using OpenAI;
using OpenAI.Images;
using Xunit.Abstractions;

namespace BrainSpawn.Server.Tests;

/// <summary>Drawing in the desktop app, for its window and for other programs. The model is a toy of a few kilobytes that lies where SD-Turbo would, and it really runs.</summary>
public sealed class PictureTests(ITestOutputHelper output)
{
    const string Fox = "A red fox in the snow", Boats = "Two blue boats on a lake", Turbo = "sd-turbo";
    static readonly string? Device = Environment.GetEnvironmentVariable("BRAINSPAWN_DEVICE") is { Length: > 0 } name ? name : null;

    /// <summary>What the head of a PNG file says.</summary>
    static (int Width, int Height) SizeOf(byte[] png)
    {
        Assert.Equal([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A], png[..8]);
        Assert.Equal("IHDR", Encoding.ASCII.GetString(png, 12, 4));
        return (BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16)), BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20)));
    }

    [Fact]
    public void Only_pictures_that_can_be_drawn_are_taken_on()
    {
        var good = Creation.Draw(Fox, "flux2-klein", 1024, 576, 7);
        Assert.Equal(good, Creation.Checked(good));
        Assert.Equal($"{Fox} {good.Id[..6]}.png", good.NameOfFile());
        Assert.Equal(("image/png", 5L), (good.MediaType, good.Work)); // four steps and the pixels
        Assert.Equal(good, JsonSerializer.Deserialize(JsonSerializer.Serialize(good, BrainJson.Default.Creation), BrainJson.Default.Creation));
        Creation[] bad = [good with { Width = 1000 }, good with { Width = 2048 }, good with { Height = 0 }, good with { Model = Turbo }, good with { Model = "kokoro-82m" }, good with { Prompt = " " },
            good with { Prompt = new string('a', Creation.LongestDescription + 1) }, good with { FileName = "fox.wav" }, good with { FileName = "../fox.png" }];
        Assert.All(bad, one => Assert.Null(Creation.Checked(one)));
        Assert.All(ModelCatalogue.Painters, m => Assert.True(m.Needs > 2_000_000_000 && m.MemoryWith(ModelCatalogue.ShortestChat) == m.Needs));
    }

    /// <summary>The window asks for three pictures and stops one. They are files in the folder afterwards, and the same seed draws the same picture.</summary>
    [Fact]
    public async Task Pictures_are_drawn_one_after_the_other_and_kept()
    {
        await using var rig = await ServerRig.StartAsync(Device);
        using var window = await rig.WindowAsync();
        window.DefaultRequestHeaders.Add("Origin", window.BaseAddress!.GetLeftPart(UriPartial.Authority));
        async Task<WorkshopState> LookAsync() => (await window.GetFromJsonAsync("/brain/made", BrainJson.Default.WorkshopState))!;
        async Task AskAsync(Creation wish) { using var answer = await window.PostAsJsonAsync("/brain/made", wish, BrainJson.Default.Creation); Assert.Equal(HttpStatusCode.Accepted, answer.StatusCode); }

        var early = Creation.Draw(Fox, Turbo, 512, 512);
        await AskAsync(early);
        Making failed;
        while ((failed = Assert.Single((await LookAsync()).Making)).State.Error is null) await Task.Delay(50);
        Assert.Equal("SD-Turbo is not on this device yet.", failed.State.Error);
        await rig.Workshop.StopAsync(early.Id);

        await ToyPainter.PutAsync(rig.Brain.Folder);
        Creation first = Creation.Draw(Fox, Turbo, 512, 512, 7), small = Creation.Draw(Boats, Turbo, 256, 256), again = Creation.Draw(Fox, Turbo, 512, 512, 7), stopped = Creation.Draw(Fox, Turbo, 512, 512);
        foreach (var wish in new[] { first, small, again, stopped }) await AskAsync(wish);
        await rig.Workshop.StopAsync(stopped.Id);
        var said = new HashSet<string?>();
        WorkshopState state;
        while ((state = await LookAsync()).Making.Count > 0)
        {
            Assert.All(state.Making, m => Assert.Null(m.State.Error));
            said.UnionWith(state.Making.Select(m => m.State.Doing));
            await Task.Delay(10);
        }
        output.WriteLine($"it said: {string.Join(", ", said)}");
        Assert.Equal([again.Id, small.Id, first.Id], state.Made.Select(m => m.Id));
        Assert.Equal([7, 7], new[] { state.Made[0].Seed!.Value, state.Made[2].Seed!.Value });
        Assert.NotNull(state.Made[1].Seed); // it was any, and now it is known

        var files = new List<byte[]>();
        foreach (var made in state.Made)
        {
            using var answer = await window.GetAsync("/brain/made/file?id=" + made.Id);
            Assert.Equal("image/png", answer.Content.Headers.ContentType!.MediaType);
            files.Add(await answer.Content.ReadAsByteArrayAsync());
            Assert.Equal((made.Width, made.Height, made.Bytes), (SizeOf(files[^1]).Width, SizeOf(files[^1]).Height, files[^1].Length));
        }
        Assert.Equal(files[0], files[2]);
        Assert.Equal(3, Directory.GetFiles(rig.Workshop.Folder).Length); // and nothing of the one that was stopped
        if (Environment.GetEnvironmentVariable("BRAINSPAWN_SHOTS") is { Length: > 0 } shots) await File.WriteAllBytesAsync(Path.Combine(shots, "toy-picture.png"), files[0]);

        Assert.Equal([Turbo], (await rig.Brain.ActivityAsync()).Loaded.Select(m => m.Name));
        Assert.True(await rig.Brain.FreeAsync());
        Assert.Empty((await rig.Brain.ActivityAsync()).Loaded);
        Assert.True(await rig.Brain.DeleteAsync(Turbo));
        Assert.Empty(Directory.GetFiles(rig.Brain.Folder, "*sd-turbo*"));
    }

    /// <summary>What an assistant asks for is drawn and kept like what the user asks for, and it reads what came of it.</summary>
    [PicturesFact]
    public async Task An_assistant_can_have_a_picture_drawn()
    {
        await using var rig = await ServerRig.StartAsync(Device);
        var tools = new OwnTools(TimeProvider.System, rig.Workshop);
        const string Ask = """{"description":"A red fox in the snow","shape":"wide"}""";
        Assert.Equal(new ToolResult("No model that draws is on this device. The user can download one on the page Create.", Failed: true), await tools.UseAsync("draw_picture", Ask, default));
        await ToyPainter.PutAsync(rig.Brain.Folder);
        Assert.Equal(new ToolResult("'description' is missing: what the picture should show.", Failed: true), await tools.UseAsync("draw_picture", """{"shape":"wide"}""", default));

        var result = await tools.UseAsync("draw_picture", Ask, default);
        output.WriteLine(result.Text);
        Assert.Equal((false, "Here is the picture: " + Fox), (result.Failed, result.Text));
        var made = Assert.Single((await rig.Workshop.LookAsync()).Made);
        Assert.Equal((result.Made, Fox, Turbo, 512, 512), (made.Id, made.Prompt, made.Model, made.Width, made.Height)); // this one draws no wide pictures

        using var enough = new CancellationTokenSource();
        var stopped = tools.UseAsync("draw_picture", Ask, enough.Token);
        enough.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => stopped);
        var after = await rig.Workshop.LookAsync();
        Assert.Equal((0, 1), (after.Making.Count, after.Made.Count));
    }

    [Fact]
    public async Task Other_programs_get_pictures_or_are_told_why_not()
    {
        await using var rig = await ServerRig.StartAsync(Device);
        await using var api = await ApiServer.StartAsync(rig.Brain, ApiTests.FreePort());
        using var http = new HttpClient { BaseAddress = new Uri(api.Address) };
        async Task<(HttpStatusCode Status, string Why)> AskAsync(object body)
        {
            using var response = await http.PostAsJsonAsync("/v1/images/generations", body);
            var text = await response.Content.ReadAsStringAsync();
            output.WriteLine($"{(int)response.StatusCode} {text[..Math.Min(200, text.Length)]}");
            return (response.StatusCode, JsonDocument.Parse(text).RootElement.GetProperty("error").GetProperty("message").GetString()!);
        }
        Assert.Equal((HttpStatusCode.NotFound, "No model that draws is on this device yet. Download it in BrainSpawn: Create."), await AskAsync(new { prompt = Fox }));
        Assert.Equal((HttpStatusCode.NotFound, "SD-Turbo is not on this device yet. Download it in BrainSpawn: Create."), await AskAsync(new { prompt = Fox, model = Turbo }));
        Assert.Equal((HttpStatusCode.NotFound, "The model 'gpt-5' does not draw. Use flux2-klein or sd-turbo."), await AskAsync(new { prompt = Fox, model = "gpt-5" }));
        Assert.Empty(Directory.GetFiles(rig.Brain.Folder)); // nothing was downloaded

        await ToyPainter.PutAsync(rig.Brain.Folder);
        Assert.Equal((HttpStatusCode.BadRequest, "'prompt' is missing: what the picture should show."), await AskAsync(new { model = Turbo }));
        Assert.Equal(HttpStatusCode.BadRequest, (await AskAsync(new { prompt = Fox, model = Turbo, size = "1024x1024" })).Status);
        Assert.Equal((HttpStatusCode.BadRequest, "'size' has to look like 512x512, and is 'large'."), await AskAsync(new { prompt = Fox, model = Turbo, size = "large" }));
        Assert.Equal((HttpStatusCode.BadRequest, "'n' has to be from 1 to 4."), await AskAsync(new { prompt = Fox, model = Turbo, n = 5 }));
        Assert.Contains("b64_json", (await AskAsync(new { prompt = Fox, model = Turbo, response_format = "url" })).Why);
        Assert.Contains("stream", (await AskAsync(new { prompt = Fox, model = Turbo, stream = true })).Why);
        using (var page = new HttpRequestMessage(HttpMethod.Post, "/v1/images/generations") { Headers = { { "Origin", "https://example.com" } }, Content = JsonContent.Create(new { prompt = Fox }) })
        using (var refused = await http.SendAsync(page)) Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);

        var client = new OpenAIClient(new ApiKeyCredential("anything"), new OpenAIClientOptions { Endpoint = new Uri(api.Address + "/v1") }).GetImageClient(Turbo);
        var one = (await client.GenerateImageAsync(Fox, new() { Size = GeneratedImageSize.W256xH256, ResponseFormat = GeneratedImageFormat.Bytes })).Value;
        Assert.Equal((256, 256), SizeOf(one.ImageBytes.ToArray()));
        var several = (await client.GenerateImagesAsync(Fox, 3)).Value;
        Assert.All(several, picture => Assert.Equal((512, 512), SizeOf(picture.ImageBytes.ToArray())));
        Assert.Equal(3, several.Select(picture => Convert.ToBase64String(picture.ImageBytes.ToArray())).Distinct().Count());
    }
}
