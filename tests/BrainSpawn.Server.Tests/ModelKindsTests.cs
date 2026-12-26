using BrainSpawn.Brain;
using SpawnDev.AI.Server;

namespace BrainSpawn.Server.Tests;

/// <summary>What the Models page says of a model before it is downloaded: whether it works, and whether there is room for it.</summary>
public sealed class ModelKindsTests
{
    [Theory]
    [InlineData("qwen3", 8_190_735_360, Works.Checked)]
    [InlineData("llama", 1_235_814_432, Works.Checked)]
    [InlineData("qwen35", 752_000_000, Works.Checked)]
    [InlineData("qwen35", 27_000_000_000, Works.Untried)]
    [InlineData("qwen35", 0, Works.Untried)] // the hub does not say how large it is
    [InlineData("gemma3", 268_098_176, Works.Checked)]
    [InlineData("gemma3", 27_009_002_240, Works.Untried)]
    [InlineData("lfm2", 1_170_340_608, Works.Checked)]
    [InlineData("lfm2", 354_483_968, Works.Untried)]
    [InlineData("mistral3", 23_572_403_200, Works.Untried)]
    [InlineData("gemma4", 11_900_000_000, Works.Checked)]
    [InlineData("gemma4", 4_500_000_000, Works.No)] // E2B and E4B: with the next version of the engine
    [InlineData("gemma4", 25_200_000_000, Works.No)]
    [InlineData("qwen35moe", 35_000_000_000, Works.No)]
    [InlineData("qwen4exp", 35_000_000_000, Works.No)]
    [InlineData("phi3", 3_800_000_000, Works.No)]
    [InlineData(null, 1_000_000_000, Works.No)]
    public void Only_what_the_engine_knows_is_offered(string? kind, long parameters, Works works) => Assert.Equal(works, ModelKinds.Of(kind, parameters));

    [Theory]
    [InlineData("qwen2", false)]
    [InlineData("qwen3", false)]
    [InlineData("llama", false)]
    [InlineData("gemma3", true)]
    [InlineData("gemma4", true)]
    [InlineData("qwen35", true)]
    [InlineData("lfm2", true)]
    [InlineData("phi3", false)] // it is not offered at all
    [InlineData(null, false)]
    public void Kinds_that_read_a_chat_in_one_step_are_for_short_chats(string? kind, bool shortOnly) => Assert.Equal(shortOnly, ModelKinds.ForShortChats(kind));

    [Fact]
    public void A_model_fits_as_well_as_the_length_of_its_chats_allows()
    {
        var model = ModelCatalogue.Default;
        var (shortest, longer) = (model.MemoryWith(ModelCatalogue.ShortestChat), model.MemoryWith(ModelCatalogue.ShortestChat * 2));
        Assert.Equal(Fitting.Unknown, model.In(0));
        Assert.Equal(Fitting.No, model.In(shortest - 1));
        Assert.Equal(Fitting.Tight, model.In(shortest));
        Assert.Equal(Fitting.Tight, model.In(longer));
        Assert.Equal(Fitting.Well, model.In(longer * 100 / 82 + 100));
        // The sign and the length of chat that the engine takes by itself have to say the same.
        foreach (var chip in new[] { 2L << 30, 4L << 30, 6L << 30, 8L << 30, 12L << 30, 24L << 30 })
            foreach (var m in ModelCatalogue.All.Where(m => m.LongestChat > ModelCatalogue.ShortestChat))
                if (m.In(chip * 85 / 100) == Fitting.Well) Assert.True(m.ChatWithin(chip * 70 / 100, int.MaxValue) > ModelCatalogue.ShortestChat, $"{m.Title} with {chip >> 30} GB");
    }

    /// <summary>The hub reports the size of one file, and that may be a small helper of the model.</summary>
    [Theory]
    [InlineData("HauhauCS/Qwen3.8-27B-Uncensored-HauhauCS-Aggressive-MTP-GGUF", 1_860_000_000, 27_000_000_000)]
    [InlineData("a/Qwen4-35B-A3B-GGUF", 600_000_000, 35_000_000_000)]
    [InlineData("unsloth/Llama-3.2-1B-Instruct-GGUF", 1_235_814_432, 1_235_814_432)]
    [InlineData("bartowski/SmolLM2-135M-Instruct-GGUF", 134_515_008, 134_515_008)]
    [InlineData("a/Qwen3-8B-distilled-from-235B-GGUF", 8_190_735_360, 8_190_735_360)]
    [InlineData("a/Mixtral-8x7B-v0.1-GGUF", 46_700_000_000, 46_700_000_000)]
    [InlineData("a/Small-3B-merged-GGUF", 27_000_000_000, 27_000_000_000)] // the file is there, so it is as large as that
    [InlineData("70B-club/tiny-4bit-128K-GGUF", 500_000_000, 500_000_000)]
    [InlineData("a/Qwen3-8B-GGUF", 0, 0)]
    public void The_name_counts_when_the_hub_reports_a_smaller_file(string name, long reported, long size) => Assert.Equal(size, ModelKinds.SizeOf(name, reported));

    /// <summary>Before a repository is opened only the number of parameters is known. The guess must not be far from what its usual file needs: sizes and layers of real files.</summary>
    [Theory]
    [InlineData(751_632_384, 484_220_320, 114_688)]      // Qwen3 0.6B, Q4_K_M
    [InlineData(1_543_714_304, 1_117_320_768, 28_672)]   // Qwen2.5 Coder 1.5B
    [InlineData(4_022_468_096, 2_497_280_256, 147_456)]  // Qwen3 4B
    [InlineData(8_190_735_360, 5_027_783_488, 147_456)]  // Qwen3 8B
    [InlineData(8_030_261_312, 4_920_739_232, 131_072)]  // Llama 3.1 8B
    public void The_guess_from_the_parameters_is_near_the_truth(long parameters, long bytes, int cache)
    {
        var needs = new ModelInfo("a", "A", "", bytes, "a/b", "c.gguf", cache).MemoryWith(ModelCatalogue.ShortestChat);
        Assert.Equal(Fitting.No, ModelKinds.Guess(parameters, needs * 7 / 10));
        Assert.NotEqual(Fitting.No, ModelKinds.Guess(parameters, needs * 13 / 10));
        Assert.Equal(Fitting.Well, ModelKinds.Guess(parameters, needs * 23 / 10)); // rather too cautious: chats of the small Qwen2.5 models take a quarter of what those of Qwen3 take
        Assert.Equal(Fitting.Unknown, ModelKinds.Guess(0, needs));
        Assert.Equal(0, ModelKinds.MemoryOf(0));
        Assert.InRange(ModelKinds.MemoryOf(parameters), needs * 7 / 10, needs * 13 / 10);
        Assert.Equal(Fitting.Unknown, ModelKinds.Guess(parameters, 0));
    }

    [Fact]
    public void Every_recommended_model_has_a_name_and_a_file_of_its_own()
    {
        Assert.Equal(ModelCatalogue.All.Count, ModelCatalogue.All.DistinctBy(m => m.Name).Count());
        Assert.Equal(ModelCatalogue.All.Count, ModelCatalogue.All.DistinctBy(m => (m.Repo, m.File)).Count());
        Assert.Equal("Qwen3 1.7B", ModelCatalogue.ForLargeDevices.Title);
        Assert.Equal("Qwen3 0.6B", ModelCatalogue.Default.Title);
    }

    /// <summary>On the real Hugging Face: the sizes written down here are those of the files, and the memory of a chat is what the header says.</summary>
    [Fact]
    public async Task The_recommended_models_are_as_they_are_written_down()
    {
        using var web = new HttpClient();
        var hub = new HuggingFaceModels(web);
        await Task.WhenAll(ModelCatalogue.All.Where(m => m.Repo != "ggml-org/models").Select(async model =>
        {
            var file = (await hub.FilesAsync(model.Repo)).Single(f => f.File == model.File);
            Assert.Equal(model.Bytes, file.SizeBytes);
            var start = await hub.StartOfAsync(file.Repo, file.File);
            Assert.NotNull(start);
            Assert.Equal(model.CachePerToken, ModelInfo.From(file, start).CachePerToken);
            Assert.True(model.LongestChat <= start.ContextLength, model.Title);
            Assert.NotEqual(Works.No, ModelKinds.Of(start.Architecture, 0));
        }));
    }
}
