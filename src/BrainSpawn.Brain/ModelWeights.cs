namespace BrainSpawn.Brain;

/// <summary>What each file of a repository needs in memory, without reading the header of each: that is a few megabytes and about a second per file.</summary>
public static class ModelWeights
{
    /// <summary>How far, by size, a file may be from one that is known.</summary>
    const double Near = 1.15;
    const int Most = 6;

    /// <summary>
    /// The same files with their figures. One that is known is enough for most models. But Qwen4 has a table that is in neither memory, and it is stored more precisely from Q5 and from Q6 on: 10.7, 14.5 and 21 GB.
    /// So for such models some more are looked into, until each has a known one near its size.
    /// </summary>
    /// <param name="files">Those that are known have <see cref="ModelInfo.Least"/>.</param>
    /// <param name="look">Reads the header of one.</param>
    public static async Task<IReadOnlyList<ModelInfo>> OfAsync(IReadOnlyList<ModelInfo> files, Func<ModelInfo, Task<ModelInfo>> look)
    {
        var known = files.Where(m => m.Least > 0).ToDictionary(m => m.Name);
        var open = files.Where(m => m is { Least: 0, IsFromHub: true }).ToList();
        if (open.Count == 0) return files;
        if (known.Count == 0)
        {
            var one = open.OrderByDescending(m => m.File.Contains("Q4_K_M", StringComparison.OrdinalIgnoreCase)).First();
            var looked = await look(one);
            if (looked.Least == 0) return files;
            known[one.Name] = looked;
        }
        ModelInfo Nearest(ModelInfo m) => known.Values.MinBy(k => Ratio(k, m))!;
        if (known.Values.Any(k => k.Apart > 0))
            foreach (var next in open.Where(m => !known.ContainsKey(m.Name)).OrderBy(m => m.Bytes).Where(m => Ratio(Nearest(m), m) > Near).Take(Most))
                try { if (await look(next) is { Least: > 0 } looked) known[next.Name] = looked; }
                catch (Exception ex) when (ex is not OutOfMemoryException) { break; } // what is known has to do
        return [.. files.Select(m => known.GetValueOrDefault(m.Name) ?? (m.Least == 0 ? m.Like(Nearest(m)) : m))];
    }

    static double Ratio(ModelInfo a, ModelInfo b) => (double)Math.Max(a.Bytes, b.Bytes) / Math.Min(a.Bytes, b.Bytes);
}
