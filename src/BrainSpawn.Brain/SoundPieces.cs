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

    /// <summary>What was heard in a piece, in the time of the whole recording. A model that did not say when each sentence was said has one part for all of it.</summary>
    public static List<SaidPart> Placed(SoundPiece piece, string text, IEnumerable<SaidPart> sentences)
    {
        var (parts, last) = (new List<SaidPart>(), piece.From);
        foreach (var s in sentences.Where(s => s.Text.Any(char.IsLetterOrDigit)))
        {
            // The model guesses a little: nothing is said before the sentence in front of it, or after the piece has ended.
            var from = Math.Clamp(piece.From + s.From, last, piece.To);
            last = Math.Clamp(piece.From + s.To, from, piece.To);
            parts.Add(new(from, last, s.Text.Trim()));
        }
        return parts.Count > 0 ? parts : text.Any(char.IsLetterOrDigit) ? [new(piece.From, piece.To, text.Trim())] : [];
    }

    /// <summary>A name that was heard wrong is wrong all along. Only whole words count, or "Ann" would be found in "announce"; large and small letters are the same.</summary>
    /// <returns>In how many places it was replaced.</returns>
    public static int Replace(List<SaidPart> parts, string find, string with)
    {
        find = find.Trim();
        if (find.Length == 0) return 0;
        // Chinese, Japanese and Thai have no spaces between words, so there is nothing to tell a whole one by.
        bool Joins(char c) => char.IsLetterOrDigit(c) && c < 0x0E00;
        var (words, count) = (new System.Text.RegularExpressions.Regex((Joins(find[0]) ? @"(?<![\p{L}\p{N}])" : "") + System.Text.RegularExpressions.Regex.Escape(find) + (Joins(find[^1]) ? @"(?![\p{L}\p{N}])" : ""), System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant), 0);
        for (var i = 0; i < parts.Count; i++)
        {
            var text = words.Replace(parts[i].Text, _ => { count++; return with.Trim(); });
            if (text != parts[i].Text) parts[i] = parts[i] with { Text = text.Trim() };
        }
        parts.RemoveAll(p => p.Text.Length == 0);
        return count;
    }

    const int Line = 42; // letters that are read at a glance, as broadcasters do it: two lines of them at once
    const double Glance = 1; // second

    /// <summary>Subtitles for a player: SRT, or WebVTT for websites. A long sentence is shown bit by bit, each for as long as its share of the letters.</summary>
    public static string Subtitles(IReadOnlyList<SaidPart> parts, bool web)
    {
        var (text, number) = (new System.Text.StringBuilder(web ? "WEBVTT\n\n" : ""), 0);
        for (var i = 0; i < parts.Count; i++)
        {
            var (part, next) = (parts[i], i + 1 < parts.Count ? parts[i + 1].From : double.MaxValue);
            var lines = Lines(part.Text);
            var (from, letters, until) = (part.From, lines.Sum(l => l.Length), Math.Max(part.To, Math.Min(next, part.From + Glance)));
            var each = (until - part.From) / Math.Max(1, letters);
            for (var l = 0; l < lines.Count; l += 2)
            {
                var two = lines.Skip(l).Take(2).ToList();
                var to = l + 2 >= lines.Count ? until : from + (each * two.Sum(t => t.Length));
                if (!web) text.Append(++number).Append('\n');
                text.Append(Exact(from, web)).Append(" --> ").Append(Exact(to, web)).Append('\n');
                foreach (var line in two) text.Append(web ? line.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;") : line).Append('\n');
                text.Append('\n');
                from = to;
            }
        }
        return text.ToString();
    }

    static string Exact(double seconds, bool web) => TimeSpan.FromMilliseconds(Math.Round(seconds * 1000)) is var t ? $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00}{(web ? '.' : ',')}{t.Milliseconds:000}" : "";

    static List<string> Lines(string sentence)
    {
        var (lines, now) = (new List<string>(), "");
        foreach (var whole in sentence.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            var word = whole;
            if (now.Length > 0 && now.Length + 1 + word.Length > Line) { lines.Add(now); now = ""; }
            for (; word.Length > Line; word = word[(Line / 2)..]) lines.Add(word[..(Line / 2)]); // Japanese and Chinese have no spaces, and their letters are twice as wide
            now = now.Length == 0 ? word : now + " " + word;
        }
        if (now.Length > 0) lines.Add(now);
        return lines;
    }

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
