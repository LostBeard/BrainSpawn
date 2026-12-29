using System.Diagnostics;

namespace BrainSpawn.Web.Brain;

/// <summary>Where the time goes between sending a question and the first word of the answer. For measurements: ?times=on in the address, and the console tells it.</summary>
public static class Times
{
    static readonly Stopwatch Clock = new();
    static readonly List<string> Said = [];
    static double _last;

    public static bool Wanted { get; set; }

    public static void Begin()
    {
        if (!Wanted) return;
        Said.Clear();
        _last = 0;
        Clock.Restart();
    }

    /// <summary>This has just been done.</summary>
    public static void Mark(string what)
    {
        if (!Wanted || !Clock.IsRunning) return;
        var now = Clock.Elapsed.TotalSeconds;
        Said.Add($"{what} {now - _last:0.00}");
        _last = now;
    }

    public static void End(string what)
    {
        if (!Wanted || !Clock.IsRunning) return;
        Mark(what);
        Clock.Stop();
        Console.WriteLine($"[times] {_last:0.00} s to the first word: {string.Join(", ", Said)}");
    }
}
