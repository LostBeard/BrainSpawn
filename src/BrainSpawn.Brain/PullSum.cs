namespace BrainSpawn.Brain;

/// <summary>A pull brings the model, then what belongs to it (the part that sees, the small model that guesses ahead), and starts to count again with each. For the user it is one download.</summary>
/// <param name="here">The model is here already, so only those come.</param>
/// <param name="besides">Their sizes, in the order in which they come. 0: it is here, or the model has none.</param>
public sealed class PullSum(JobReport report, bool here, params long[] besides)
{
    readonly Queue<long> _waiting = new(besides.Where(b => b > 0));
    string? _digest;
    long _before, _total;
    bool _besides;

    /// <param name="digest">Which file it is about. The pull gives each a name of its own.</param>
    public void Take(string? digest, long done, long total)
    {
        if (_digest is not null && digest is not null && digest != _digest) 
        {
            _before = here && !_besides ? 0 : _total;
            _besides = true;
            _waiting.TryDequeue(out _);
        }
        else if (here && !_besides && _waiting.Count > 0)
        {
            _digest ??= digest;
            return; // the model itself, all of which is there
        }
        _digest = digest ?? _digest;
        _total = _before + total;
        report(_before + done, _total + _waiting.Sum());
    }
}
