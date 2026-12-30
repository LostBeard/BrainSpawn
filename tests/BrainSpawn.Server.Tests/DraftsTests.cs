using BrainSpawn.Brain;
using SpawnDev.AI.Server;

namespace BrainSpawn.Server.Tests;

/// <summary>The small model that guesses ahead for Gemma 4: what is said about its size before the download, and where it goes.</summary>
public sealed class DraftsTests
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
}
