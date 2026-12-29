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
    [InlineData("gemma4", 4_500_000_000, Works.Checked)] // E2B and E4B
    [InlineData("gemma4", 25_200_000_000, Works.Untried)]
    [InlineData("qwen35moe", 35_000_000_000, Works.Untried)]
    [InlineData("qwen4exp", 35_000_000_000, Works.Checked)]
    [InlineData("qwen4exp", 56_400_000_000, Works.Checked)] // as the hub counts it
    [InlineData("qwen4exp", 235_000_000_000, Works.Untried)]
    [InlineData("gpt-oss", 20_900_000_000, Works.Checked)]
    [InlineData("gpt-oss", 116_800_000_000, Works.Untried)]
    [InlineData("phi3", 3_800_000_000, Works.Checked)] // Phi-4-mini
    [InlineData("phi3", 14_000_000_000, Works.Untried)]
    [InlineData("deepseek2", 16_000_000_000, Works.Untried)]
    [InlineData("dory2", 3_970_000_000, Works.Checked)]
    [InlineData("rwkv7", 3_000_000_000, Works.No)]
    [InlineData("bert", 100_000_000, Works.No)] // the engine runs these three, but they cannot chat
    [InlineData("nomic-bert", 137_000_000, Works.No)]
    [InlineData("gemma-embedding", 303_000_000, Works.No)]
    [InlineData(null, 1_000_000_000, Works.No)]
    public void Only_what_the_engine_knows_is_offered(string? kind, long parameters, Works works) => Assert.Equal(works, ModelKinds.Of(kind, parameters));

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

    [Theory]
    [InlineData("unsloth/Qwen4-35B-A3B-GGUF", 56_376_690_560, 35_000_000_000)] // with its tables
    [InlineData("unsloth/Qwen3-4B-GGUF", 4_022_468_096, 4_000_000_000)]
    [InlineData("unsloth/gemma-4-E4B-it-GGUF", 7_518_069_290, 7_518_069_290)] // E4B is no size
    [InlineData("someone/8B-from-235B-GGUF", 8_190_000_000, 8_000_000_000)]
    [InlineData("someone/other-GGUF", 1_720_000_000, 1_720_000_000)]
    public void A_model_has_the_size_that_people_know_it_by(string name, long counted, long size) => Assert.Equal(size, ModelKinds.KnownAs(name, counted));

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
        Fitting Guess(long parameters, long memory) => ModelKinds.Guess(new HubRepo("a/b", 1, 1, "llama", 4096, parameters, false, null, null) { Quantizations = ["Q4_K_M", "Q8_0"] }, memory);
        Assert.Equal(Fitting.No, Guess(parameters, needs * 7 / 10));
        Assert.NotEqual(Fitting.No, Guess(parameters, needs * 13 / 10));
        Assert.Equal(Fitting.Well, Guess(parameters, needs * 23 / 10)); // rather too cautious: chats of the small Qwen2.5 models take a quarter of what those of Qwen3 take
        Assert.Equal(Fitting.Unknown, Guess(0, needs));
        Assert.Equal(0, ModelKinds.MemoryOf(0));
        Assert.InRange(ModelKinds.MemoryOf(parameters), needs * 7 / 10, needs * 13 / 10);
        Assert.Equal(Fitting.Unknown, Guess(parameters, 0));
    }

    /// <summary>What the headers of real files say they need at least on the chip with 4,096 tokens (2026-12-28). By their size alone none of them seemed to fit into 12 GB.</summary>
    [Theory]
    [InlineData("unsloth/Qwen4-35B-A3B-GGUF", "qwen4exp", 35_000_000_000, 4_720_000_000)]
    [InlineData("unsloth/Qwen3.6-35B-A3B-GGUF", "qwen35moe", 35_000_000_000, 4_170_000_000)]
    [InlineData("unsloth/Qwen3-Coder-30B-A3B-Instruct-GGUF", "qwen3moe", 30_500_000_000, 3_020_000_000)]
    [InlineData("unsloth/gemma-4-26B-A4B-it-GGUF", "gemma4", 26_000_000_000, 5_110_000_000)]
    [InlineData("unsloth/gpt-oss-20b-GGUF", "gpt-oss", 20_900_000_000, 3_640_000_000)]
    public void A_mixture_of_experts_fits_when_the_part_does_that_has_to_be_on_the_chip(string name, string kind, long parameters, long needs)
    {
        var repo = new HubRepo(name, 1, 1, kind, 4096, parameters, false, null, null) { Quantizations = ["Q4_K_M", "Q8_0"] };
        Assert.InRange((double)ModelKinds.PartOf(repo) / needs, 0.9, 1.5);
        Assert.Equal(Fitting.Tight, ModelKinds.Guess(repo, 10_950_000_000)); // an RTX 2060 with 12 GB
        Assert.Equal(Fitting.No, ModelKinds.Guess(repo, 1_825_000_000));
        Assert.Equal(0, ModelKinds.PartOf(repo with { Id = "a/Llama-3.1-70B-GGUF", Architecture = "llama" }));
    }

    [Fact]
    public void Every_recommended_model_has_a_name_and_a_file_of_its_own()
    {
        Assert.Equal(ModelCatalogue.All.Count, ModelCatalogue.All.DistinctBy(m => m.Name).Count());
        Assert.Equal(ModelCatalogue.All.Count, ModelCatalogue.All.DistinctBy(m => (m.Repo, m.File)).Count());
        Assert.Equal("Qwen3 1.7B", ModelCatalogue.ForLargeDevices.Title);
        Assert.Equal("Qwen3 0.6B", ModelCatalogue.Default.Title);
    }

    /// <summary>From the real headers. The first is of a kind that chats, and only its header says that it makes vectors.</summary>
    [Theory]
    [InlineData("Qwen/Qwen3-Embedding-0.6B-GGUF", "Qwen3-Embedding-0.6B-Q8_0.gguf", ModelKinds.NotForChat)]
    [InlineData("nomic-ai/nomic-embed-text-v1.5-GGUF", "nomic-embed-text-v1.5.Q8_0.gguf", ModelKinds.NotForChat)]
    [InlineData("niruai/NVIDIA-Nemotron-Labs-Dory2.0-4B-GGUF", "Dory2.0-4B-Q4_K_M.gguf", null)]
    [InlineData("Qwen/Qwen3-0.6B-GGUF", "Qwen3-0.6B-Q8_0.gguf", null)]
    public async Task What_cannot_chat_is_refused_before_its_download(string repo, string file, string? why)
    {
        using var web = new HttpClient();
        Assert.Equal(why, ModelKinds.InTheWay(await new HuggingFaceModels(web).SupportAsync(repo, file)));
    }

    /// <summary>On the real Hugging Face: the sizes written down here are those of the files, and the memory of a chat is what the header says.</summary>
    [Fact]
    public async Task The_recommended_models_are_as_they_are_written_down()
    {
        using var web = new HttpClient();
        var hub = new HuggingFaceModels(web);
        List<string> others = [];
        await Task.WhenAll(ModelCatalogue.All.Where(m => m.Repo != "ggml-org/models").Select(async model =>
        {
            var file = (await hub.FilesAsync(model.Repo)).Single(f => f.File == model.File);
            Assert.Equal(model.Bytes, file.SizeBytes);
            var start = await hub.StartOfAsync(file.Repo, file.File);
            Assert.NotNull(start);
            var whole = ModelInfo.From(file, start).With(await FarHeader.ReadAsync(web, file.Repo, file.File));
            if ((model.CachePerToken, model.Least, model.Outside) != (whole.CachePerToken, whole.Least, whole.Outside)) lock (others) others.Add($"{model.Title}: {whole.CachePerToken}, Least = {whole.Least}, Outside = {whole.Outside}");
            Assert.True((whole.Thinks || !model.Thinks) && (whole.KnowsTools || !model.KnowsTools) && !whole.OtherFormat, $"{model.Title} is said to think or to know tools, and its file does not say so"); // what it can do and does badly is left out on purpose
            Assert.True(model.LongestChat <= start.ContextLength, model.Title);
            Assert.NotEqual(Works.No, ModelKinds.Of(start.Architecture, 0));
        }));
        Assert.True(others.Count == 0, "Their headers say: " + string.Join("; ", others));
    }

    /// <summary>Names of real files, 2026-12-28.</summary>
    [Theory]
    [InlineData("MTP/mtp-gemma-4-E4B-it-Q8_0.gguf", true)]
    [InlineData("mtp-gemma-4-E4B-it.gguf", true)]
    [InlineData("mtp/draft-Qwen4-35B-A3B-RP-Uncensored-4bit.gguf", true)]
    [InlineData("dflash-gemma-4-31B-it-Q8_0.gguf", true)]
    [InlineData("DFlash2/GLM-5.3-Flash-DFlash2-Q4_K_M.gguf", true)]
    [InlineData("mmproj-F16.gguf", true)]
    [InlineData("dspark-Inkling-2-Mini-Q8_0.gguf", true)]
    [InlineData("dspark/dspark-Inkling-2-Mini-BF16.gguf", true)]
    [InlineData("Inkling-2-Mini-UD-Q2_K_XL.gguf", false)]
    [InlineData("gemma-4-E4B-it-mmproj.gguf", true)]
    [InlineData("Huihui-Qwen3.5-4B-abliterated.mmproj-Q8_0.gguf", true)]
    [InlineData("imatrix_unsloth.gguf", true)]
    [InlineData("gemma-4-E4B-it-Q4_K_M.gguf", false)]
    [InlineData("UD-Q4_K_XL/Qwen4-35B-A3B-UD-Q4_K_XL-00001-of-00002.gguf", false)]
    [InlineData("Qwen3.5-9B-The-Defiant-Fable-Uncnr-Heretic-NEO-MAX-MTP-IQ2_M.gguf", false)]
    [InlineData("Qwen4-35B-A3B-AD-IQ2-NoMTP.gguf", false)]
    [InlineData("DeepSeek-V4.1-Flash-1214-IQ2_XXS-Q2_K-imatrix.gguf", false)]
    public void What_only_helps_a_model_is_known_by_its_name(string file, bool helps) => Assert.Equal(helps, ModelKinds.IsHelper(file));
}
