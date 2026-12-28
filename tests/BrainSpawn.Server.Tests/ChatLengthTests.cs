using BrainSpawn.Brain;
using SpawnDev.AI.Server;

namespace BrainSpawn.Server.Tests;

/// <summary>An estimate of the memory chooses the length of a chat only when the user has not. It never takes away what was chosen.</summary>
public class ChatLengthTests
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

    [Fact]
    public void Without_a_graphics_chip_it_stays_short_by_itself() => Assert.Equal(8192, ModelCatalogue.Default.ChatOn(0, 64L << 30, processor: true));

    /// <summary>As the library holds the experts of a mixture: in arrays that stay where they are. 21 GB of them were still there when the next model looked for room.</summary>
    [Fact]
    public void The_memory_of_a_dropped_model_is_given_back_at_once()
    {
        const int Size = 300_000_000;
        static long Held() { using var me = System.Diagnostics.Process.GetCurrentProcess(); return me.PrivateMemorySize64; }
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static void Use() => Array.Fill(GC.AllocateUninitializedArray<byte>(Size, pinned: true), (byte)1);

        var said = new List<string>();
        Use();
        var before = Held();
        UsedMemory.GiveBack(said.Add, long.MaxValue);
        Assert.Empty(said);
        UsedMemory.GiveBack(said.Add, Size / 2);
        Assert.Matches(@"^gave back .+ of memory in \d+ ms; after \d+ ms .+ are free, and \.NET says .+$", Assert.Single(said));
        Assert.InRange(before - Held(), Size / 2, long.MaxValue);
    }

    /// <summary>The library goes by what .NET says is free. That once stood still 6 GB too low, and the experts stayed in the file.</summary>
    [Fact]
    public void The_next_model_waits_until_NET_has_seen_what_is_free()
    {
        static (long Seen, int Looks) Look(long free, params long[] says)
        {
            var looks = 0;
            return (UsedMemory.Renewed(() => free, () => says[Math.Min(looks++, says.Length - 1)], 600, _ => { }), looks);
        }

        Assert.Equal((28_900, 1), Look(29_000, 28_900));
        Assert.Equal((29_100, 1), Look(29_000, 29_100));
        Assert.Equal((28_900, 4), Look(29_000, 22_600, 22_600, 22_600, 28_900));
        Assert.Equal((22_600, 20), Look(29_000, 22_600)); // it gives up, and the log shows both figures
    }

    /// <summary>The free memory is still rising when the old model's memory has been given back.</summary>
    [Fact]
    public void The_next_model_waits_until_the_free_memory_has_stopped_rising()
    {
        static (long Free, int Waited) Wait(Func<int, long> freeAfter)
        {
            var waited = 0;
            return (UsedMemory.Settled(() => freeAfter(waited), ms => waited += ms), waited);
        }

        Assert.Equal((27_500, 500), Wait(_ => 27_500));
        Assert.Equal((27_500, 1_000), Wait(ms => ms < 500 ? 23_509 + ms : 27_500));
        Assert.Equal((27_500, 900), Wait(ms => ms < 400 ? 23_509 : 27_500)); // it stands still for a moment on the way
        Assert.Equal(3_000, Wait(ms => ms).Waited);                          // never longer, whatever another program does
        Assert.Equal((9_000, 500), Wait(ms => 9_000 - ms));
    }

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
        Assert.InRange((double)guessed.Outside / real.Outside, 0.75, 1.35);
    }
}
