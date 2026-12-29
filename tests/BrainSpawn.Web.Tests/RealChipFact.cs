namespace BrainSpawn.Web.Tests;

/// <summary>Runs with BRAINSPAWN_GPU=real only.</summary>
public sealed class RealChipFactAttribute : FactAttribute
{
    public RealChipFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("BRAINSPAWN_GPU") is not ("real" or "strong")) Skip = "Needs this machine's own graphics chip: BRAINSPAWN_GPU=real";
    }
}
