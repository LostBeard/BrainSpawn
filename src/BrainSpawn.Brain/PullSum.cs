namespace BrainSpawn.Brain;

/// <summary>A pull brings the model, and after it the part that sees, and starts to count again with that. For the user it is one download.</summary>
/// <param name="here">The model is here already, so only the part that sees comes.</param>
/// <param name="eyes">The size of that part. 0: it is here, or the model has none.</param>
public sealed class PullSum(JobReport report, bool here, long eyes)
{
    string? _digest;
    long _before, _total;

    /// <param name="digest">Which file it is about. The pull gives each a name of its own.</param>
    public void Take(string? digest, long done, long total)
    {
        if (_digest is not null && digest is not null && digest != _digest) (_before, eyes) = (here ? 0 : _total, 0);
        else if (here && _before == 0 && eyes > 0)
        {
            _digest ??= digest;
            return; // the model itself, all of which is there
        }
        _digest = digest ?? _digest;
        _total = _before + total;
        report(_before + done, _total + eyes);
    }
}
