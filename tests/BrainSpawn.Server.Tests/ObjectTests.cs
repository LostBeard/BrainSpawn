using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BrainSpawn.Brain;
using BrainSpawn.Hive;
using SpawnDev.AI.Server;
using Xunit.Abstractions;

namespace BrainSpawn.Server.Tests;

/// <summary>3D objects, as far as they go without the model of 11 GB.</summary>
public sealed class ObjectTests(ITestOutputHelper output)
{
    static readonly string? Device = Environment.GetEnvironmentVariable("BRAINSPAWN_DEVICE") is { Length: > 0 } name ? name : null;
    static readonly Creation Photo = Creation.Bring("A blue teapot.jpg", 640, 480) with { FileName = "A blue teapot.png" };

    [Fact]
    public void Only_objects_that_can_be_made_are_taken_on()
    {
        var good = Creation.Shape(Photo, 7);
        Assert.Equal(good, Creation.Checked(good));
        Assert.Equal((Photo.Id, "A blue teapot", $"A blue teapot {good.Id[..6]}.glb", "model/gltf-binary", 6L), (good.From, good.Prompt, good.NameOfFile(), good.MediaType, good.Work));
        Assert.Equal(good, JsonSerializer.Deserialize(JsonSerializer.Serialize(good, BrainJson.Default.Creation), BrainJson.Default.Creation));
        Assert.Equal(good, Creation.Wish(good with { FileName = good.NameOfFile(), Bytes = 9 }));
        Assert.Equal(good, JsonSerializer.Deserialize(JsonSerializer.Serialize(new MakeWish(Guid.NewGuid(), good), HiveJson.Default.MakeWish), HiveJson.Default.MakeWish)!.What); // another device reads the same
        Assert.Equal(Creation.LongestDescription, Creation.Shape(Photo with { Prompt = new string('a', Creation.LongestPrompt) }).Prompt.Length);
        Creation[] bad = [good with { From = null }, good with { From = $"{Photo.Id} {good.Id}" }, good with { From = "../fox" }, good with { Model = "sd-turbo" }, good with { Prompt = "" }, good with { FileName = "teapot.png" }];
        Assert.All(bad, one => Assert.Null(Creation.Checked(one)));

        // From any picture, and from nothing else.
        Assert.All(new[] { Photo, Creation.Draw("A teapot", "sd-turbo", 512, 512) }, picture => Assert.True(good.Suits(picture)));
        Assert.All(new[] { good, Creation.Film("A teapot", 704, 480, 1), Creation.Say("Tea", NaturalVoice.Default), Creation.Record("Ann", 9) }, other => Assert.False(good.Suits(other)));
        Assert.False(Creation.Film("A teapot", 704, 480, 1).Suits(good));
        Assert.True(good.LargestFile > 50_000_000);
    }

    [Fact]
    public void Its_licences_and_all_its_files_are_named()
    {
        var model = ModelCatalogue.ForObjects;
        Assert.True(model is { Terms: { Address: { } first, Second: { } second }, Needs: > 3_000_000_000 } && first.StartsWith("https://", StringComparison.Ordinal) && second.StartsWith("https://", StringComparison.Ordinal));
        Assert.Equal((15, "11.2 GB"), (model.Files.Distinct().Count(), model.Size));
        Assert.Contains(("briaai/RMBG-1.4", "onnx/model.onnx"), model.Files);
        Assert.Contains(model, ModelCatalogue.Makers);
    }

    [Fact]
    public void It_says_how_far_an_object_is()
    {
        var said = new List<(long, long, string?)>();
        var asked = Creation.Shape(Photo, 7).ToShape((done, total, doing) => said.Add((done, total, doing)), new(8, 8, new byte[256]));
        Assert.Equal((7, "trellis2", 8), (asked.Seed, asked.Model, asked.Picture.Width));
        foreach (var stage in Enum.GetValues<AiMeshStage>()) asked.Progress!(stage);
        Assert.Equal([(0, 6, "Finding the object in the picture"), (1, 6, "Looking at it"), (2, 6, "Creating the rough shape"), (3, 6, "Making the surface"), (4, 6, "Coloring it"), (5, 6, "Making the file")], said);
    }

    [Fact]
    public async Task Without_the_model_it_says_so_and_downloads_nothing()
    {
        await using var rig = await ServerRig.StartAsync(Device);
        using var window = await rig.WindowAsync();
        window.DefaultRequestHeaders.Add("Origin", window.BaseAddress!.GetLeftPart(UriPartial.Authority));
        using (var refused = await window.PostAsJsonAsync("/brain/made", Creation.Shape(Photo) with { From = null }, BrainJson.Default.Creation)) Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        using var picture = new ByteArrayContent(PngEncoder.EncodeRgba(new byte[4 * 64 * 64], 64, 64));
        using var kept = await window.PostAsync("/brain/made/given?name=teapot.png", picture);
        var given = (await kept.Content.ReadFromJsonAsync(BrainJson.Default.Creation))!;
        using (var taken = await window.PostAsJsonAsync("/brain/made", Creation.Shape(given), BrainJson.Default.Creation)) Assert.Equal(HttpStatusCode.Accepted, taken.StatusCode);
        Making failed;
        while ((failed = Assert.Single((await window.GetFromJsonAsync("/brain/made", BrainJson.Default.WorkshopState))!.Making)).State.Error is null) await Task.Delay(50);
        output.WriteLine(failed.State.Error);
        Assert.Contains("TRELLIS.2", failed.State.Error);
        Assert.Contains("n't on this device", failed.State.Error);
        Assert.Empty(Directory.GetFiles(rig.Brain.Folder, "*", SearchOption.AllDirectories));
    }
}
