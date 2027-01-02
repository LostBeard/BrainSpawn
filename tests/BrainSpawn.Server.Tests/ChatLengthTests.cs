using BrainSpawn.Brain;
using SpawnDev.AI.Server;

namespace BrainSpawn.Server.Tests;

/// <summary>An estimate of the memory chooses the length of a chat only when the user has not. It never takes away what was chosen.</summary>
public class ChatLengthTests(Xunit.Abstractions.ITestOutputHelper output)
{
    /// <summary>Qwen4 35B-A3B in UD-Q4_K_XL: 36 GB of file, of which 4.6 have to be on the chip.</summary>
    static readonly ModelInfo Qwen4 = new("qwen4", "Qwen4", "", 36_620_000_000, "a/b", "c.gguf", 22_784, LongestChat: 1_048_576) { Least = 4_631_171_584, Outside = 21_390_000_000, LookedInto = true };

    static ModelInfo Named(string name) => name == "qwen4" ? Qwen4 : ModelCatalogue.Find(name)!;

    [Theory]
    [InlineData("qwen4", 12, 262_144, 262_144)] // runs so in another program, on an RTX 2060
    [InlineData("qwen4", 6, 262_144, 262_144)]  // whether that works, only trying it shows
    [InlineData("qwen4", 12, 2_000_000, 1_048_576)]
    [InlineData("qwen3:4b-q4_k_m", 2, 32_768, 32_768)]
    [InlineData("qwen3:4b-q4_k_m", 24, 262_144, 40_960)] // it was made for no more
    [InlineData("qwen3:4b-q4_k_m", 24, 4096, 4096)]
    public void What_is_chosen_counts_whatever_the_estimate_says(string model, int gigabytes, int chosen, int expected)
    {
        Assert.Equal(expected, Named(model).ChatOn(chosen, (long)gigabytes << 30, processor: false));
        Assert.Equal(expected, Named(model).ChatOn(chosen, (long)gigabytes << 30, processor: true));
        Assert.Equal(expected, (Named(model) with { CachePerToken = 0, Least = 0 }).ChatOn(chosen, (long)gigabytes << 30, processor: false)); // nothing is known about its memory
    }

    [Theory]
    [InlineData("qwen4", 6, 4096)]
    [InlineData("qwen4", 8, 32_768)]
    [InlineData("qwen4", 12, 32_768)]
    [InlineData("qwen4", 24, 65_536)]
    [InlineData("qwen4", 48, 262_144)] // all of it is on the chip, and there is room to spare
    [InlineData("dory2:4b-q4_k_m", 6, 8192)]
    [InlineData("dory2:4b-q4_k_m", 8, 32_768)]
    [InlineData("dory2:4b-q4_k_m", 12, 65_536)]
    [InlineData("qwen3:4b-q4_k_m", 6, 8192)]
    [InlineData("qwen3:4b-q4_k_m", 12, 40_960)]
    [InlineData("qwen3:0.6b-q8_0", 2, 4096)]
    public void By_itself_the_length_follows_the_memory(string model, int gigabytes, int expected) => Assert.Equal(expected, Named(model).ChatOn(0, (long)gigabytes << 30, processor: false));

    /// <summary>On NVIDIA the experts give their memory back only when the chat needs it.</summary>
    [Theory]
    [InlineData("qwen4", 6, 8192)]
    [InlineData("qwen4", 8, 65_536)]
    [InlineData("qwen4", 12, 262_144)]
    [InlineData("qwen4", 24, 524_288)]
    [InlineData("qwen4", 48, 262_144)] // all of it is on the chip, and there nothing grows
    public void Where_its_memory_grows_a_chat_can_be_long_by_itself(string model, int gigabytes, int expected) => Assert.Equal(expected, Named(model).ChatOn(0, (long)gigabytes << 30, processor: false, grows: true));

    [Fact]
    public void Without_a_graphics_chip_it_stays_short_by_itself() => Assert.Equal(8192, ModelCatalogue.Default.ChatOn(0, 64L << 30, processor: true));

    /// <summary>From the header on Hugging Face, of which a few megabytes are read. The model is in two files.</summary>
    [Fact]
    public async Task A_mixture_of_experts_needs_a_part_of_its_file_on_the_chip()
    {
        using var web = new HttpClient();
        var files = await new HuggingFaceModels(web).FilesAsync("unsloth/Qwen4-35B-A3B-GGUF");
        var file = files.Single(f => f.File.Contains("UD-Q4_K_XL"));
        var model = ModelInfo.From(file, null).With(await FarHeader.ReadAsync(web, file.Repo, file.File));
        Assert.True(model is { LookedInto: true, LongestChat: 1_048_576 });
        Assert.InRange(model.CachePerToken, 20_000, 26_000);
        Assert.InRange(model.MemoryWith(ModelCatalogue.ShortestChat), 4_000_000_000, 5_500_000_000);
        Assert.InRange(model.MemoryWith(262_144), 9_500_000_000, 11_500_000_000);
        Assert.InRange(model.Outside, 18_000_000_000, 23_000_000_000);

        // The other files of the repository are not looked into. What is said of them has to be near the truth all the same.
        var small = ModelInfo.From(files.Single(f => f.File.Contains("UD-Q2_K_XL")), null);
        var (guessed, real) = (small.Like(model), small.With(await FarHeader.ReadAsync(web, small.Repo, small.File)));
        Assert.InRange((double)guessed.MemoryWith(ModelCatalogue.ShortestChat) / real.MemoryWith(ModelCatalogue.ShortestChat), 0.85, 1.15);
        Assert.InRange((double)guessed.Outside / real.Outside, 0.85, 1.15);

    }

    /// <summary>The headers as they were on Hugging Face on 2026-12-29: size, what has to be on the chip, and the experts, in GB. Each file has to be told near the truth, though only some are looked into.</summary>
    [Theory]
    [InlineData(6, "UD-Q2_K_XL UD-Q4_K_XL", "UD-IQ1_S 21.89 3.11 7.88|UD-IQ2_XXS 23.92 3.32 9.75|UD-IQ2_M 26.61 3.38 12.47|UD-Q2_K_XL 27.68 3.67 13.27|UD-Q3_K_XL 30.88 4.09 16.14|UD-IQ4_XS 32.04 3.87 17.45|UD-Q4_K_M 35.18 4.40 20.15|UD-Q4_K_XL 36.62 4.63 21.39|UD-Q5_K_S 41.26 4.65 22.08|UD-Q5_K_XL 43.20 4.59 24.14|UD-Q6_K 50.95 4.63 25.28|UD-Q6_K_XL 52.21 4.79 26.42|Q8_0 59.99 5.01 34.23")] // Qwen4 35B-A3B, of which two are on our list
    [InlineData(1, "", "UD-IQ1_S 9.04 1.95 8.12|Q2_K 11.26 1.93 10.49|Q3_K_M 14.71 2.27 13.82|Q4_K_M 18.56 2.61 17.55|Q5_K_M 21.73 2.95 20.57|Q6_K 25.09 3.31 23.78|Q8_0 32.48 4.12 30.80")] // Qwen3 30B-A3B
    public async Task What_each_file_of_a_mixture_needs_is_told_near_the_truth(int most, string known, string table)
    {
        ModelInfo Bare(string name, double bytes) => new($"hf.co/a/b:{name}", name, "", (long)(bytes * 1e9), "a/b", name + ".gguf", 0, 262_144);
        var real = table.Split('|').Select(r => r.Split(' ')).ToDictionary(r => r[0], r => Bare(r[0], Number(r[1])) with { CachePerToken = 1000, Least = (long)(Number(r[2]) * 1e9), Outside = (long)(Number(r[3]) * 1e9) });
        var looks = 0;
        var said = await ModelWeights.OfAsync([.. real.Select(r => known.Split(' ').Contains(r.Key) ? r.Value : Bare(r.Key, r.Value.Bytes / 1e9))], m => { looks++; return Task.FromResult(real[m.Title]); });
        foreach (var one in said) output.WriteLine($"{one.Title} {one.Bytes / 1e9:0.0} GB: chip {one.Least / 1e9:0.0} (really {real[one.Title].Least / 1e9:0.0}), outside {one.Outside / 1e9:0.0} (really {real[one.Title].Outside / 1e9:0.0})");
        output.WriteLine($"{looks} looked into");
        Assert.InRange(looks, 1, most);
        Assert.All(said, one =>
        {
            Assert.InRange((double)one.Least / real[one.Title].Least, 0.85, 1.15);
            Assert.InRange((double)one.Outside / real[one.Title].Outside, 0.88, 1.12);
        });
        Assert.Equal(said.OrderBy(m => m.Bytes).Select(m => m.Title), said.OrderBy(m => m.Outside).Select(m => m.Title)); // no larger file seems to need less than a smaller one

        static double Number(string text) => double.Parse(text, System.Globalization.CultureInfo.InvariantCulture);
        }
}
