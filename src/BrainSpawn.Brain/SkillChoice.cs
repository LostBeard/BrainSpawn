namespace BrainSpawn.Brain;

/// <summary>Which skill fits a question, by what both mean: <see cref="ModelCatalogue.ForSearch"/> makes numbers of them. What was measured is in Plans/skills.md.</summary>
public static class SkillChoice
{
    /// <summary>How close a skill has to be. Found with one set of skills and questions, and then tried with another: a little lower, and questions about anything at all get a skill.</summary>
    public const double Near = .25;

    /// <summary>What is compared with the question.</summary>
    public static string Words(Skill skill) => $"{skill.Name.Replace('-', ' ')}: {skill.About}";

    /// <summary>The place of the one that fits best. Null: none does.</summary>
    /// <param name="skills">One for each skill. All have the length 1, like <paramref name="question"/>.</param>
    public static int? Closest(float[] question, IReadOnlyList<float[]> skills)
    {
        var (best, place) = (Near, (int?)null);
        for (var i = 0; i < skills.Count; i++)
            if (Closeness(question, skills[i]) is var close && close >= best) (best, place) = (close, i);
        return place;
    }

    public static double Closeness(float[] a, float[] b)
    {
        if (a.Length != b.Length) throw new ArgumentException("These numbers are from two different models.");
        var sum = 0.0;
        for (var i = 0; i < a.Length; i++) sum += (double)a[i] * b[i];
        return sum;
    }
}
