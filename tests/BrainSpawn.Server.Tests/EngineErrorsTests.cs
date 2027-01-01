using BrainSpawn.Brain;

namespace BrainSpawn.Server.Tests;

public sealed class EngineErrorsTests
{
    /// <summary>As two iPhones said it on 2026-12-31.</summary>
    [Fact]
    public void A_full_disk_is_told_in_plain_words()
    {
        var said = EngineErrors.Plainly("The model cache could not store hf_Qwen_Qwen3-0.6B-GGUF_main_Qwen3-0.6B-Q8_0.gguf: InvalidStateError: Failed to write to file");
        Assert.Contains("storage may be full", said);
        Assert.DoesNotContain("InvalidStateError", said);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("GET https://huggingface.co/x failed 4 times")]
    public void Other_errors_stay_as_they_are(string? error) => Assert.Equal(error, EngineErrors.Plainly(error));
}
