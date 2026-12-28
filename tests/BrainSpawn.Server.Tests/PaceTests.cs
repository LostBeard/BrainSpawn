using BrainSpawn.Brain;

namespace BrainSpawn.Server.Tests;

/// <summary>How fast a model will write, from what others wrote on the same chip.</summary>
public sealed class PaceTests
{
    static Measured Known(long bytes, params double[] last) => new("chip", "known", bytes, [.. last]);

    /// <summary>All measured, from Qwen3 0.6B: on a GeForce 940MX with 2 GB, and on an RTX 2060 with 12 GB. A fifth off is good enough for "about".</summary>
    [Theory]
    [InlineData(18.3, 386_404_992, 22.5)]     // SmolLM2 360M
    [InlineData(18.3, 1_107_000_000, 9.8)]    // Qwen3 1.7B in 4 bits
    [InlineData(217.1, 386_404_992, 263.6)]
    [InlineData(217.1, 2_220_088_992, 112.5)] // Qwen3 1.7B in 8 bits
    public void The_speed_of_one_model_tells_that_of_another(double known, long bytes, double measured) =>
        Assert.InRange(Pace.Of(bytes, [Known(639_446_688, known)])!.Value, measured * 0.8, measured * 1.2);

    [Theory]
    [InlineData(2_000_000_000, false)]
    [InlineData(8_000_000_000, true)]
    [InlineData(150_000_000, true)]
    public void Far_from_what_was_measured_no_number_is_said(long bytes, bool far) => Assert.Equal(far, Pace.IsFar(bytes, [Known(639_446_688, 18), Known(1_185_376, 180)]));

    [Fact]
    public void The_nearest_size_counts_and_a_toy_does_not()
    {
        Assert.Equal(5, Pace.Of(2_000_000_000, [Known(400_000_000, 100), Known(1_000_000_000, 10, 4)])!.Value, 0.1); // and its best answer
        Assert.Null(Pace.Of(2_000_000_000, [Known(1_185_376, 180)]));
        Assert.Null(Pace.Of(2_000_000_000, []));
        Assert.Null(Pace.Of(0, [Known(400_000_000, 100)]));
    }

    [Theory]
    [InlineData("Qwen3-30B-A3B-Q4_K_M.gguf", false)]
    [InlineData("Mixtral-8x7B-Instruct-v0.1.Q4_K_M.gguf", false)]
    [InlineData("someone/thing qwen3moe", false)]
    [InlineData("Qwen3-1.7B-Q8_0.gguf", true)]
    [InlineData("gemma-3-4b-it-Q4_K_M.gguf", true)]
    [InlineData("Llama-3.2-3B-Instruct-Q4_K_M.gguf", true)]
    public void Of_a_mixture_of_experts_nothing_is_said(string file, bool said) => Assert.Equal(said, Pace.ReadsAll(file));

    [Theory]
    [InlineData(0.5, "less than a word a second", "slower than you read")]
    [InlineData(6.3, "about 5 words a second", "about as fast as you read")]
    [InlineData(18, "about 14 words a second", "much faster than you read")]
    [InlineData(213, "about 160 words a second", "much faster than you read")]
    public void It_is_said_in_words(double tokens, string number, string reading) => Assert.Equal((number, reading), (Pace.InWords(tokens), Pace.BesideReading(tokens)));

    /// <summary>The two graphics chips that the guess goes by: 2 GB and 12 GB.</summary>
    [Theory]
    [InlineData(2_147_483_648, 18)]
    [InlineData(12_884_901_888, 213)]
    public void The_guess_is_that_of_the_chips_it_was_made_from(long memory, double measured) =>
        Assert.InRange(Pace.Guess(639_446_688, DeviceWork.PowerOf(false, "NVIDIA GeForce", memory)), measured * 0.8, measured * 1.25);
}
