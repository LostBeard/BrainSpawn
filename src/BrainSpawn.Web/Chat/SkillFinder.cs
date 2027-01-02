using BrainSpawn.Brain;
using BrainSpawn.Web.Brain;
using BrainSpawn.Web.Services;

namespace BrainSpawn.Web.Chat;

/// <summary>Finds a skill that fits a question, when the user wants that. No chat model is asked, so it is the same with small and large ones.</summary>
public sealed class SkillFinder(BrainClient brain, SkillList skills, LocalStore store)
{
    const string Key = "brainspawn.skills.find";

    /// <summary>A question does not wait longer than this: an answer without a skill is better than none.</summary>
    static readonly TimeSpan Longest = TimeSpan.FromSeconds(15);

    readonly Dictionary<string, float[]> _known = []; // by the words they were made of

    public static ModelInfo Model => ModelCatalogue.ForSearch;

    /// <summary>Whether this device can do it at all.</summary>
    public bool Possible => brain.Missing is null && brain.StateOf(Model) is not null;

    /// <summary>What it needs is here.</summary>
    public bool Ready => brain.StateOf(Model) is { Complete: true };

    /// <summary>Why no skill could be looked for the last time. Null: it worked, or nobody has asked yet.</summary>
    public string? Problem { get; private set; }

    /// <summary>Which skill was the closest to the last question, and how close. For tests: whether it was close enough is another matter.</summary>
    public string? Last { get; private set; }

    public bool On { get => store.Get(Key) == "on"; set => store.Set(Key, value ? "on" : null); }

    /// <summary>The one that fits. Null: none does, or it could not be found out. That never stops an answer.</summary>
    /// <param name="who">The assistant that is asked, if it is one alone.</param>
    public async Task<SkillUse?> FindAsync(string question, Assistant? who, CancellationToken stop)
    {
        if (!On || !Possible || !Ready) return null;
        using var soon = CancellationTokenSource.CreateLinkedTokenSource(stop);
        soon.CancelAfter(Longest);
        try
        {
            await skills.LoadAsync();
            var all = skills.With(who).Select(s => s.Skill).ToList();
            if (all.Count == 0) return null;
            var words = all.ConvertAll(SkillChoice.Words);
            var missing = words.Where(w => !_known.ContainsKey(w)).Distinct().ToList();
            var made = await brain.MeaningsAsync([question, .. missing], soon.Token);
            Problem = null;
            for (var i = 0; i < missing.Count; i++) _known[missing[i]] = made[i + 1];
            var close = words.ConvertAll(w => SkillChoice.Closeness(made[0], _known[w]));
            Last = $"{all[close.IndexOf(close.Max())].Name} {close.Max().ToString("F4", System.Globalization.CultureInfo.InvariantCulture)}";
            return SkillChoice.Closest(made[0], words.ConvertAll(w => _known[w])) is { } place ? new(all[place].Name, all[place].Text, Found: true) : null;
        }
        catch (Exception ex)
        {
            if (stop.IsCancellationRequested) return null;
            Problem = ex is OperationCanceledException ? "It took too long." : ex.Message;
            Console.WriteLine($"[brainspawn] no skill was looked for: {ex.Message}");
            return null;
        }
    }
}
