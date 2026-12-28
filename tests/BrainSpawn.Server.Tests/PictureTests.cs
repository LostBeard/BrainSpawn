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
using SpawnDev.AI.Server;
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

        // From other pictures: only the one that can, and not from too many.
        string[] ids = [.. Enumerable.Range(0, Creation.MostSources + 1).Select(_ => Guid.NewGuid().ToString("N"))];
        var changed = good with { From = $"{ids[0]} {ids[1]}" };
        Assert.Equal(changed, Creation.Checked(changed));
        Assert.Equal(ids[..2], changed.Sources());
        Assert.Null(Creation.Checked(changed with { From = string.Join(' ', ids) }));
        Assert.Null(Creation.Checked(changed with { From = "../fox" }));
        Assert.Null(Creation.Checked(changed with { Model = Turbo, Width = 512, Height = 512 }));
        var given = Creation.Bring(@"C:\holiday\The old boat.jpeg", 900, 1200);
        Assert.Equal(("The old boat", "Your picture"), (given.Prompt, Creation.Bring(null, 9, 9).Prompt));
        Assert.Null(Creation.Checked(given)); // without a file it is nothing
        Assert.NotNull(Creation.Checked(given with { FileName = given.NameOfFile() }));
        Assert.All(new[] { (900, 1200, 768, 1024), (512, 512, 512, 512), (4000, 3000, 1024, 768), (16, 16, 256, 256), (3000, 100, 1024, 256), (100, 3000, 256, 1024), (700, 501, 704, 496) }, s =>
        {
            Assert.Equal((s.Item3, s.Item4), Creation.SizeLike(s.Item1, s.Item2));
            Assert.Null(ModelCatalogue.Painting("flux2-klein")!.WrongSize(s.Item3, s.Item4));
        });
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
        Assert.Equal("SD-Turbo isn't on this device yet.", failed.State.Error);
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

    /// <summary>A picture of the user's lies in the library like the others. What is to be made from it is told in words when it cannot be.</summary>
    [Fact]
    public async Task A_picture_of_the_users_is_kept_and_can_be_changed()
    {
        await using var rig = await ServerRig.StartAsync(Device);
        using var window = await rig.WindowAsync();
        window.DefaultRequestHeaders.Add("Origin", window.BaseAddress!.GetLeftPart(UriPartial.Authority));
        var png = PngEncoder.EncodeRgba([.. Enumerable.Range(0, 40 * 30 * 4).Select(i => (byte)(i % 4 == 3 ? 255 : i / 20))], 40, 30);
        using (var refused = await window.PostAsync("/brain/made/given?name=fox.gif", new ByteArrayContent("GIF89a, and nothing that could be read as a picture"u8.ToArray())))
            Assert.Equal((HttpStatusCode.BadRequest, "a picture has to be a PNG file"), (refused.StatusCode, await refused.Content.ReadAsStringAsync()));
        Creation given;
        using (var answer = await window.PostAsync("/brain/made/given?name=" + Uri.EscapeDataString("../The old boat.png"), new ByteArrayContent(png)))
            given = (await answer.Content.ReadFromJsonAsync(BrainJson.Default.Creation))!;
        Assert.Equal((Creation.Given, "The old boat", 40, 30, png.Length), (given.Kind, given.Prompt, given.Width, given.Height, given.Bytes));
        Assert.Equal(given, Assert.Single((await rig.Workshop.LookAsync()).Made));
        Assert.Equal(png, await window.GetByteArrayAsync("/brain/made/file?id=" + given.Id));
        Assert.Equal(given.FileName, Path.GetFileName(Assert.Single(Directory.GetFiles(rig.Workshop.Folder, "*.png"))));

        async Task<string?> WhyNotAsync(Creation wish)
        {
            using (var answer = await window.PostAsJsonAsync("/brain/made", wish, BrainJson.Default.Creation)) Assert.Equal(HttpStatusCode.Accepted, answer.StatusCode);
            Making failed;
            while ((failed = Assert.Single((await rig.Workshop.LookAsync()).Making)).State.Error is null) await Task.Delay(50);
            await rig.Workshop.StopAsync(wish.Id);
            return failed.State.Error;
        }
        var winter = Creation.Draw("Make it winter", "flux2-klein", 512, 384) with { From = given.Id };
        Assert.Equal("FLUX.2 klein isn't on this device yet.", await WhyNotAsync(winter));
        await rig.Workshop.DeleteAsync(given.Id);
        Assert.Equal("A picture needed for this is no longer in the library.", await WhyNotAsync(winter with { Id = Guid.NewGuid().ToString("N") }));
        using (var nothing = await window.PostAsJsonAsync("/brain/made", given, BrainJson.Default.Creation)) Assert.Equal(HttpStatusCode.BadRequest, nothing.StatusCode); // nothing is made that way
        Assert.Empty(Directory.GetFiles(rig.Workshop.Folder));
    }

    /// <summary>What an assistant asks for is drawn and kept like what the user asks for, and it reads what came of it.</summary>
    [PicturesFact]
    public async Task An_assistant_can_have_a_picture_drawn()
    {
        await using var rig = await ServerRig.StartAsync(Device);
        var tools = new OwnTools(TimeProvider.System, rig.Workshop);
        const string Ask = """{"description":"A red fox in the snow","shape":"wide"}""";
        Assert.Equal(new ToolResult("There is no model that draws, neither here nor on a connected device. The user can download one on the page Create.", Failed: true), await tools.UseAsync("draw_picture", Ask, default));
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

    /// <summary>Anybody who may ask can send any file. The app has to be there afterwards, and must not have filled the memory. SpawnDev.ILGPU.ML before 5.8.84 did not survive the first of these files.</summary>
    [Fact]
    public async Task Files_that_are_made_to_hurt_do_not()
    {
        await using var rig = await ServerRig.StartAsync(Device);
        await using var api = await ApiServer.StartAsync(rig.Brain, ApiTests.FreePort());
        using var http = new HttpClient { BaseAddress = new Uri(api.Address) };
        using var window = await rig.WindowAsync();
        window.DefaultRequestHeaders.Add("Origin", window.BaseAddress!.GetLeftPart(UriPartial.Authority));
        foreach (var (what, file, fine) in new[] { ("an endless table", HarmfulPng.EndlessTable(), true), ("a long part", HarmfulPng.LongPart(), false), ("a huge size", HarmfulPng.Huge(), false), ("a bomb", HarmfulPng.Bomb(300 << 20), true) })
        {
            var least = long.MaxValue; // other tests run beside this one, and what they take is counted too
            for (var turn = 0; turn < 3 && least > 32 << 20; turn++)
            {
                var before = GC.GetTotalAllocatedBytes(precise: true);
                using var kept = await window.PostAsync("/brain/made/given?name=picture.png", new ByteArrayContent(file) { Headers = { ContentType = new("image/png") } });
                var body = new { prompt = Fox, image = Convert.ToBase64String(file) };
                using var changed = await http.PostAsJsonAsync("/v1/images/edits", body);
                var taken = GC.GetTotalAllocatedBytes(precise: true) - before;
                output.WriteLine($"{what}, {file.Length:N0} bytes: {(int)kept.StatusCode} {await kept.Content.ReadAsStringAsync()} | {(int)changed.StatusCode} {await changed.Content.ReadAsStringAsync()} | {taken:N0} bytes taken");
                // What only has something strange beside its pixels is a picture all the same. No model is here to change it, so that is what is said then.
                Assert.Equal((fine ? HttpStatusCode.OK : HttpStatusCode.BadRequest, fine ? HttpStatusCode.NotFound : HttpStatusCode.BadRequest), (kept.StatusCode, changed.StatusCode));
                least = Math.Min(least, taken);
            }
            Assert.InRange(least, 0, 32 << 20);
        }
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
        Assert.Equal((HttpStatusCode.NotFound, "This device doesn't have a model that can create pictures yet. Download it in BrainSpawn: Create."), await AskAsync(new { prompt = Fox }));
        Assert.Equal((HttpStatusCode.NotFound, "SD-Turbo isn't on this device yet. Download it in BrainSpawn: Create."), await AskAsync(new { prompt = Fox, model = Turbo }));
        Assert.Equal((HttpStatusCode.NotFound, "The model 'gpt-5' can't create pictures. Use flux2-klein or sd-turbo."), await AskAsync(new { prompt = Fox, model = "gpt-5" }));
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

        // Changing them. The one that is here cannot, so the refusals show what has arrived.
        var file = one.ImageBytes.ToArray();
        foreach (var (model, content, status, why) in new[] { (Turbo, file, 400, "sd-turbo cannot change pictures."), ("dall-e-2", file, 404, "This device doesn't have a model that can edit pictures yet."), ("dall-e-2", file[..200], 400, "this PNG file cannot be read") })
        {
            using var stream = new MemoryStream(content);
            var other = new OpenAIClient(new ApiKeyCredential("anything"), new OpenAIClientOptions { Endpoint = new Uri(api.Address + "/v1") }).GetImageClient(model);
            var refused = await Assert.ThrowsAsync<ClientResultException>(() => other.GenerateImageEditAsync(stream, "fox.png", "Make it winter"));
            Assert.Equal(status, refused.Status);
            Assert.Contains(why, refused.Message);
        }
        async Task<(HttpStatusCode Status, string Why)> ChangeAsync(object body)
        {
            using var response = await http.PostAsJsonAsync("/v1/images/edits", body);
            return (response.StatusCode, (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetProperty("message").GetString()!);
        }
        var url = "data:image/png;base64," + Convert.ToBase64String(file);
        Assert.Equal((HttpStatusCode.NotFound, "This device doesn't have a model that can edit pictures yet. Download it in BrainSpawn: Create."), await ChangeAsync(new { prompt = Fox, images = new[] { new { image_url = url } } }));
        Assert.Equal((HttpStatusCode.BadRequest, "'images' is missing: the pictures to change."), await ChangeAsync(new { prompt = Fox }));
        Assert.Equal((HttpStatusCode.BadRequest, "flux2-klein takes up to 10 pictures."), await ChangeAsync(new { prompt = Fox, image = Enumerable.Repeat(url, 10).Append("no picture") })); // counted before any is decoded
        Assert.Equal((HttpStatusCode.BadRequest, "'mask' is not supported. Say in the prompt what should change."), await ChangeAsync(new { prompt = Fox, image = url, mask = url }));
        Assert.Equal((HttpStatusCode.BadRequest, "Pictures are not fetched from an address. Send them as data URLs."), await ChangeAsync(new { prompt = Fox, image = "https://example.com/fox.png" }));
        Assert.Equal((HttpStatusCode.BadRequest, "A picture isn't valid base64."), await ChangeAsync(new { prompt = Fox, image = "fox!" }));
        Assert.Equal(HttpStatusCode.BadRequest, (await ChangeAsync(new { prompt = Fox, image = Convert.ToBase64String("GIF89a, and nothing that could be read"u8) })).Status);
    }
}
