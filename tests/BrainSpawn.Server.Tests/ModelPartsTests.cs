using BrainSpawn.Brain;
using SpawnDev.AI.Server;

namespace BrainSpawn.Server.Tests;

/// <summary>Large models are cut into several files. For the user they are one.</summary>
public sealed class ModelPartsTests
{
    [Fact]
    public void All_files_of_a_model_count()
    {
        var whole = ModelInfo.From(new("hf.co/a/b-GGUF:Q8_0", "a/b-GGUF", "b-Q8_0.gguf", 5, "Q8_0", null), null);
        Assert.Equal([("a/b-GGUF", "b-Q8_0.gguf")], whole.Files);
        var cut = ModelInfo.From(new("hf.co/a/b-GGUF:Q2_K_XL", "a/b-GGUF", "UD/b-UD-Q2_K_XL-00001-of-00002.gguf", 27_700_000_000, "Q2_K_XL", null) { Parts = 2 }, null);
        Assert.Equal([("a/b-GGUF", "UD/b-UD-Q2_K_XL-00001-of-00002.gguf"), ("a/b-GGUF", "UD/b-UD-Q2_K_XL-00002-of-00002.gguf")], cut.Files);
        Assert.True(cut is { IsFromHub: true, Title: "b Q2_K_XL", Size: "27.7 GB" });
    }

    [Theory]
    [InlineData("qwen3", "Q4_K_M", true, Works.Checked)]
    [InlineData("qwen2", "Q4_K_M", false, Works.Partly)] // DeepSeek R1
    [InlineData("mistral3", "Q4_K_M", true, Works.Untried)]
    [InlineData("mistral3", "Q4_K_M", false, Works.Partly)]
    [InlineData("phi3", "Q4_K_M", false, Works.No)]
    [InlineData("qwen3", "Q2_K", true, Works.No)]
    public void The_sign_says_the_worst_that_is_known(string kind, string format, bool chat, Works works)
        => Assert.Equal(works, ModelKinds.Of(new HubRepo("a/b", 1, 1, kind, 4096, 1_500_000_000, false, null, null) { Quantizations = [format], KnownFormat = chat }));

    [Theory]
    [InlineData("qwen35", "IQ2_XXS IQ3_S", false)]
    [InlineData("qwen35", "IQ2_XXS Q8_0", true)]
    [InlineData("qwen3", "Q4_K_M", true)]
    [InlineData("qwen3", "", true)] // the hub said nothing about its files
    [InlineData("qwen3", "Q2_K Q3_K_S", false)]
    public void A_repository_is_offered_when_one_of_its_files_can_be_read(string kind, string formats, bool readable)
        => Assert.Equal(readable, ModelKinds.HasReadable(formats.Split(' ', StringSplitOptions.RemoveEmptyEntries), kind));
}
