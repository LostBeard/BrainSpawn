using BrainSpawn.Brain;
using Microsoft.Playwright;
using SpawnDev.AI.Server;
using Xunit.Abstractions;

namespace BrainSpawn.Server.Tests;

/// <summary>The small model that guesses ahead for Gemma 4: what is said about its size before the download, and where it goes.</summary>
public sealed class DraftsTests(ITestOutputHelper output)
{
    static readonly ModelInfo Gemma = ModelCatalogue.All.Single(m => m.Title == "Gemma 4 E4B");

    [Fact]
    public void It_counts_only_where_it_comes()
    {
        Assert.Equal(Gemma.Bytes + Gemma.EyesBytes, Gemma.DownloadOn(false));
        Assert.Equal(Gemma.DownloadOn(false) + Gemma.DraftsBytes, Gemma.DownloadOn(true));
        Assert.Equal(["Gemma 4 E4B"], ModelCatalogue.All.Where(m => m.Drafts is not null).Select(m => m.Title));
        Assert.All(ModelCatalogue.All, m => Assert.Equal(m.Drafts is null, m.DraftsBytes == 0));
    }

    /// <summary>Other kinds have such files beside them too, and the engine has no use for those.</summary>
    [Theory]
    [InlineData("gemma4", true)]
    [InlineData("gemma3", false)]
    [InlineData(null, false)]
    public void Only_Gemma_4_gets_it(string? kind, bool gets)
    {
        var file = new HubFile("hf.co/a/b-GGUF:Q8_0", "a/b-GGUF", "b-Q8_0.gguf", 5, "Q8_0", null) { DraftFile = "mtp-Q8_0.gguf", DraftBytes = 3 };
        var model = ModelInfo.From(file, null).Drafting(file, kind);
        Assert.Equal((gets ? "mtp-Q8_0.gguf" : null, gets ? 8 : 5), (model.Drafts, model.DownloadOn(true)));
    }

    /// <summary>Hugging Face itself is asked: a wrong size on our list would be a wrong promise.</summary>
    [Fact]
    public async Task Our_list_is_right_about_it()
    {
        using var web = new HttpClient();
        var hub = new HuggingFaceModels(web);
        var file = (await hub.FilesAsync(Gemma.Repo)).Single(f => f.File == Gemma.File);
        Assert.Equal((Gemma.Bytes, Gemma.EyesBytes, Gemma.DraftsBytes), (file.SizeBytes, file.VisionBytes, file.DraftBytes));
        var found = ModelInfo.From(file, await hub.StartOfAsync(file.Repo, file.File));
        Assert.Equal((Gemma.Drafts, Gemma.DownloadOn(true)), (found.Drafts, found.DownloadOn(true)));
    }

    [Theory]
    [InlineData("cpu")]
    [InlineData(null)]
    public async Task It_comes_with_CUDA_only_and_goes_with_its_model(string? device)
    {
        await using var rig = await ServerRig.StartAsync(device);
        var state = await rig.Brain.StateAsync();
        Assert.Equal(rig.Brain.ChipInUse.EndsWith("(CUDA)", StringComparison.Ordinal), state.Drafts);

        var part = Path.Combine(rig.Brain.Folder, "hf_unsloth_gemma-4-E4B-it-GGUF_main_MTP_mtp-gemma-4-E4B-it-Q8_0.gguf");
        await File.WriteAllBytesAsync(part, [1, 2, 3]);
        Assert.True(await rig.Brain.DeleteAsync(Gemma.Name));
        Assert.False(File.Exists(part), string.Join(", ", Directory.GetFiles(rig.Brain.Folder)));
    }

    /// <summary>Who has the model from before is told that it is missing, but only where it would help.</summary>
    [Theory]
    [InlineData("cpu")]
    [InlineData(null)]
    public async Task A_model_that_was_here_before_lacks_it(string? device)
    {
        await using var rig = await ServerRig.StartAsync(device);
        async Task<ModelState> LookAsync() => (await rig.Brain.StateAsync()).Models.Single(m => m.Name == Gemma.Name);
        Assert.False((await LookAsync()).LacksDrafts); // nothing is here, so nothing is missing
        async Task PutAsync(string name) // three bytes that the store takes for a whole file
        {
            var file = Path.Combine(rig.Brain.Folder, "hf_unsloth_gemma-4-E4B-it-GGUF_main_" + name);
            await File.WriteAllBytesAsync(file, [1, 2, 3]);
            await File.WriteAllTextAsync(file + ".meta", "v=1\nurl=\ntotal=3\nreceived=3\ncomplete=1\netag=\n");
        }
        await PutAsync(Gemma.File);
        Assert.True(await LookAsync() is { Complete: true, Sees: false } here && here.LacksDrafts == rig.Brain.ChipInUse.EndsWith("(CUDA)", StringComparison.Ordinal));
        await PutAsync("MTP_mtp-gemma-4-E4B-it-Q8_0.gguf");
        Assert.True(await LookAsync() is { Complete: true, LacksDrafts: false });
    }

    [WindowTheory]
    [InlineData(true, true, "Download 99 MB", "With another 99 MB, it can write some answers faster, code most of all.")]
    [InlineData(false, true, "Download 1.1 GB", "That download also helps it write some answers faster, code most of all.")]
    [InlineData(false, false, "Download 990 MB", null)]
    [InlineData(true, false, null, null)]
    public async Task The_page_offers_what_is_missing(bool sees, bool lacks, string? button, string? note)
    {
        await using var app = await ToyWindow.OpenAsync(output, "models", instead: state => state with
        {
            Drafts = true,
            Models = [.. state.Models.Select(m => m.Name == Gemma.Name ? m with { Bytes = Gemma.Bytes, Complete = true, Sees = sees, LacksDrafts = lacks } : m)],
        });
        var row = app.Page.Locator($"[data-model='{Gemma.Name}']").First;
        await Assertions.Expect(row).ToBeVisibleAsync(new() { Timeout = 60_000 });
        await app.ShotAsync($"helper-{(sees ? "sees" : "blind")}-{(lacks ? "lacks" : "has")}");
        if (button is null) await Assertions.Expect(row.Locator("[data-rest]")).ToHaveCountAsync(0);
        else await Assertions.Expect(row.Locator("[data-rest]")).ToHaveTextAsync(button);
        if (note is null) await Assertions.Expect(row.Locator("[data-slower]")).ToHaveCountAsync(0);
        else await Assertions.Expect(row.Locator("[data-slower]")).ToHaveTextAsync(note);
    }
}
