namespace BrainSpawn.Brain;

/// <summary>One piece of a recording, in seconds from its beginning.</summary>
public sealed record SoundPiece(double From, double To);

/// <summary>What was said in one piece of a recording.</summary>
public sealed record SaidPart(double From, double To, string Text);

/// <summary>
/// Cuts a recording into pieces that a speech model can hear in one go. It is cut where nobody speaks, so that no word is torn apart, and silence is left out: a model that gets nothing makes words up.
/// </summary>
public static class SoundPieces
{
    /// <summary>For each second, how often it is looked at how loud it is.</summary>
    public const int PerSecond = 50;

    /// <summary>In seconds. Whisper hears 30 at once, and some room is kept on both sides of a pause.</summary>
    public const double Longest = 28;

    const double Silence = 0.002; // of 1, as for the microphone: a quiet room is about 0.0005, a low voice about 0.02
    const double Pause = 1.5, Shortest = 5, Room = 0.2, Gap = 0.3; // seconds

    /// <summary>How loud it is, from 0 to 1, <see cref="PerSecond"/> times a second.</summary>
    public static float[] Levels(ReadOnlySpan<float> sound, int rate)
    {
        var size = rate / PerSecond;
        var levels = new float[(sound.Length + size - 1) / size];
        for (var i = 0; i < levels.Length; i++)
        {
            var part = sound[(i * size)..Math.Min(sound.Length, (i + 1) * size)];
            var sum = 0.0;
            foreach (var s in part) sum += s * s;
            levels[i] = (float)Math.Sqrt(sum / part.Length);
        }
        return levels;
    }

    /// <summary>The pieces in their order. None when nothing can be heard.</summary>
    public static List<SoundPiece> Cut(IReadOnlyList<float> levels)
    {
        var pieces = new List<SoundPiece>();
        if (levels.Count == 0) return pieces;
        // Between words, a recording is as quiet as the place where it was made. What is far below the loud parts counts as a pause there.
        var quiet = Math.Max(Silence, levels.Order().ElementAt(levels.Count * 9 / 10) * 0.08);
        for (var at = 0; ;)
        {
            while (at < levels.Count && levels[at] <= Silence) at++;
            if (at == levels.Count) return pieces;
            var end = End(at);
            var last = end;
            while (last > at && levels[last - 1] <= Silence) last--;
            var before = pieces.Count > 0 ? pieces[^1].To : 0;
            pieces.Add(new(Math.Max(before, Seconds(at) - Room), Math.Min(Seconds(end), Seconds(last) + Room)));
            at = end;
        }

        int End(int begin)
        {
            var (limit, still) = (begin + Frames(Longest), 0);
            for (var i = begin; i < Math.Min(limit, levels.Count); i++)
            {
                still = levels[i] <= quiet ? still + 1 : 0;
                if (still >= Frames(Pause) && i + 1 - still >= begin + Frames(Shortest)) return i + 1;
            }
            if (levels.Count <= limit) return levels.Count;
            // Nobody stopped for long: then between two words, as late as the quietest place allows.
            var (best, lowest, size) = (limit, double.MaxValue, Frames(Gap));
            for (var i = begin + Frames(Longest / 2); i + size <= limit; i++)
            {
                var sum = 0.0;
                for (var k = 0; k < size; k++) sum += levels[i + k];
                if (sum <= lowest) (lowest, best) = (sum, i + (size / 2));
            }
            // Words can follow each other so closely that there is one inside. The gap beside it is the better place.
            return Enumerable.Range(Math.Max(begin + 1, best - (size / 2)), size).MinBy(i => levels[Math.Min(i, levels.Count - 1)] + levels[i - 1]);
        }
    }

    static int Frames(double seconds) => (int)Math.Round(seconds * PerSecond);
    static double Seconds(int frames) => (double)frames / PerSecond;

    /// <summary>"0:07", or "1:02:07" in a long recording.</summary>
    public static string Time(double seconds) => TimeSpan.FromSeconds(seconds) is var t && t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";

    /// <summary>All of it as one text. Without times, what was said without a long pause between stays together.</summary>
    public static string Text(IReadOnlyList<SaidPart> parts, bool times)
    {
        var text = new System.Text.StringBuilder();
        for (var i = 0; i < parts.Count; i++)
        {
            if (i > 0) text.Append(times ? "\n" : parts[i].From - parts[i - 1].To >= 1 ? "\n\n" : " ");
            if (times) text.Append($"[{Time(parts[i].From)}] ");
            text.Append(parts[i].Text);
        }
        return text.ToString();
    }
}
