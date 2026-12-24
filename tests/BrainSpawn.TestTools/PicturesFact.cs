namespace BrainSpawn.TestTools;

/// <summary>The app offers to draw only where the real model would fit: on a graphics chip with 3.3 GB. Who has one sets BRAINSPAWN_TEST_PICTURES=1. The model of these tests is a toy.</summary>
public sealed class PicturesFactAttribute : FactAttribute
{
    public PicturesFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("BRAINSPAWN_TEST_PICTURES") != "1") Skip = "BRAINSPAWN_TEST_PICTURES is not 1: no graphics chip with 3.3 GB.";
    }
}
