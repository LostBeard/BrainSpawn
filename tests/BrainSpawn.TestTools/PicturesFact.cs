namespace BrainSpawn.TestTools;

/// <summary>The app offers to draw only where the real model would fit: on a graphics chip with 3.3 GB. Who has one sets BRAINSPAWN_TEST_PICTURES=1. The model of these tests is a toy.</summary>
public sealed class PicturesFactAttribute : FactAttribute
{
    /// <param name="chat">It also needs a real chat model.</param>
    public PicturesFactAttribute(bool chat = false)
    {
        if (chat && Environment.GetEnvironmentVariable("BRAINSPAWN_TEST_MODELS") is not { Length: > 0 }) Skip = "Needs a real model: set BRAINSPAWN_TEST_MODELS to a models folder with Qwen3 0.6B";
        if (Environment.GetEnvironmentVariable("BRAINSPAWN_TEST_PICTURES") != "1") Skip = "BRAINSPAWN_TEST_PICTURES is not 1: no graphics chip with 3.3 GB.";
    }
}
