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
    [InlineData("phi3", "Q4_K_M", false, Works.Partly)]
    [InlineData("deepseek2", "Q4_K_M", true, Works.Untried)]
    [InlineData("falcon", "Q4_K_M", true, Works.No)]
    [InlineData("qwen3", "Q2_K", true, Works.Checked)]
    [InlineData("qwen3", "Q4_0_4_4", true, Works.No)] // made for one kind of processor
    public void The_sign_says_the_worst_that_is_known(string kind, string format, bool chat, Works works)
        => Assert.Equal(works, ModelKinds.Of(new HubRepo("a/b", 1, 1, kind, 4096, 1_500_000_000, false, null, null) { Quantizations = [format], KnownFormat = chat }));

    [Theory]
    [InlineData("qwen35", "Q2_K Q3_K_M", true)]
    [InlineData("qwen35", "Q4_0_4_4 Q8_0", true)]
    [InlineData("qwen3", "Q4_K_M", true)]
    [InlineData("qwen3", "", true)] // the hub said nothing about its files
    [InlineData("qwen3", "Q2_K Q3_K_S", true)]
    [InlineData("llama", "Q4_0_4_4 Q4_0_8_8", false)]
    [InlineData("llama", "IQ3_XXS", true)] // has parts in IQ2_S
    [InlineData("llama", "IQ3_XS", true)]
    [InlineData("llama", "IQ3_M", true)]
    [InlineData("llama", "IQ4_XS", true)]
    public void A_repository_is_offered_when_one_of_its_files_can_be_read(string kind, string formats, bool readable)
        => Assert.Equal(readable, ModelKinds.HasReadable(formats.Split(' ', StringSplitOptions.RemoveEmptyEntries), kind));

    /// <summary>8 billion numbers: about 5.6 GB with the usual file, 4.3 GB with IQ3_XS and 9.3 GB with Q8_0.</summary>
    [Theory]
    [InlineData("Q4_K_M Q8_0", 5_000_000_000, 0, Fitting.No)]
    [InlineData("Q4_K_M IQ3_XS", 5_000_000_000, 0, Fitting.Tight)]
    [InlineData("Q4_K_M Q2_K", 4_000_000_000, 0, Fitting.Tight)]
    [InlineData("Q8_0 Q4_0_4_4", 6_000_000_000, 0, Fitting.No)] // the smaller one cannot be read
    [InlineData("Q4_K_M IQ3_XS", 4_000_000_000, 0, Fitting.No)]
    [InlineData("Q4_K_M Q8_0", 9_000_000_000, 0, Fitting.Well)]
    [InlineData("Q8_0", 9_000_000_000, 0, Fitting.No)] // nothing smaller is there
    [InlineData("", 5_000_000_000, 0, Fitting.No)] // the hub said nothing about its files
    [InlineData("Q4_K_M Q8_0", 0, 5_000_000_000, Fitting.No)] // a browser
    [InlineData("Q4_K_M IQ3_XS", 0, 5_000_000_000, Fitting.Unknown)]
    [InlineData("Q4_K_M", 0, 0, Fitting.Unknown)]
    public void The_smallest_file_that_can_be_read_decides_whether_a_model_fits(string formats, long memory, long most, Fitting fit)
        => Assert.Equal(fit, ModelKinds.Guess(new HubRepo("a/b", 1, 1, "llama", 4096, 8_000_000_000, false, null, null) { Quantizations = formats.Split(' ', StringSplitOptions.RemoveEmptyEntries) }, memory, most));

    [Theory]
    [InlineData("Qwen3-1.7B.i1-IQ3_XS.gguf", true)]
    [InlineData("Q2_K/big-Q2_K-00001-of-00002.gguf", true)]
    [InlineData("a-UD-IQ1_S.gguf", true)]
    [InlineData("a-IQ4_XS.gguf", false)]
    [InlineData("a-Q4_K_M.gguf", false)]
    [InlineData("FAQ3_bot-Q8_0.gguf", false)]
    public void Files_with_three_bits_and_fewer_answer_worse(string file, bool coarse) => Assert.Equal(coarse, ModelKinds.IsCoarse(file));

    [Theory]
    [InlineData("hf.co/a/b:Q4_K_M", 1, "Q4_K_M")]
    [InlineData("hf.co/a/b:Q4_K_M", 3, "Q4_K_M")]
    [InlineData("hf.co/a/b:coder-q2_k-00001-of-00002", 2, "coder-q2_k in 2 files")]
    [InlineData("hf.co/a/b:UD-Q4_K_XL-V2/flash-UD-Q4_K_XL-00001-of-00004", 4, "UD-Q4_K_XL-V2/flash-UD-Q4_K_XL in 4 files")]
    [InlineData("hf.co/a/b:notes:35b-Q8_0", 1, "notes:35b-Q8_0")]
    public void A_file_is_called_what_tells_it_from_the_others(string name, int parts, string variant) => Assert.Equal(variant, ModelInfo.VariantOf(name, parts));
}
