using System.Text;
using System.Text.RegularExpressions;

namespace BrainSpawn.Brain;

/// <param name="Who">Whose name stands before it.</param>
/// <param name="ByUser">Else a model has written it.</param>
public sealed record GistLine(string Who, bool ByUser, string Text);

/// <summary>
/// A chat that has grown too long for its model. The model gets the beginning as a few of its sentences, and the rest word for word. Without that the engine leaves out the oldest messages, and the model
/// knows nothing of them any more: neither the user's name nor what they were at.
/// <para>
/// The sentences are chosen here, and not summed up by the model. Of 24 facts from six chats Qwen3 0.6B kept 19 to 22 the first time, and 2 after five times: it had put "[Insert Name]" in their place.
/// With the sentences it knew 23 of them, and 24 after fifteen times.
/// </para>
/// </summary>
public static partial class Gist
{
    /// <summary>In tokens. Little beside even the shortest chat.</summary>
    static int Longest(int context) => context / 8;

    /// <summary>Of a text, roughly and rather too many. English has four letters to a token, most other languages less. What an engine has counted says how far off it is.</summary>
    public static int Tokens(string text) => Encoding.UTF8.GetByteCount(text) / 3 + 6;

    /// <summary>How many of the messages, from the first, are to be shortened. 0: all of them fit as they are, or there is nothing but the question.</summary>
    /// <param name="sizes">Of each message, in tokens. The last one is always kept.</param>
    /// <param name="first">Of what the model is told before them.</param>
    /// <param name="context">What the model can read at once, its answer included.</param>
    /// <param name="answer">The longest answer it may give.</param>
    /// <param name="begins">Whether what is kept may begin with this message: with a question, and not with its answer.</param>
    public static int Cut(IReadOnlyList<int> sizes, int first, int context, int answer, Func<int, bool> begins)
    {
        var room = context - Math.Min(answer, context / 4) - first;
        if (sizes.Sum() <= room) return 0;
        var (keep, kept, from) = ((room - Longest(context)) / 2, 0, -1); // half of it stays free, so that the next time is a while away: each time the model reads all of it anew
        for (var i = sizes.Count - 1; i > 0; i--)
        {
            kept += sizes[i];
            if (from >= 0 && kept > keep) break;
            if (begins(i)) from = i;
        }
        return Math.Max(from, 0);
    }

    /// <summary>What a model is told in the place of the beginning.</summary>
    public static string Told(string gist) => "This chat is long, and its beginning is left out here. These sentences are from it:\n" + gist;

    /// <summary>
    /// The sentences that say most: what the user has stated in a short message, the first one of all before the others; how each answer begins; what was asked; and how long texts begin and end. Of the same
    /// kind, the later ones come first.
    /// </summary>
    /// <param name="context">What the model can read at once.</param>
    public static string Of(IReadOnlyList<GistLine> said, int context)
    {
        const int ShortMessage = 600, LongSentence = 240;
        var all = new List<(int Message, int Place, string Text, int Rank)>();
        for (var m = 0; m < said.Count; m++)
        {
            var (text, byUser) = (said[m].Text.Trim(), said[m].ByUser);
            var sentences = Sentence().Split(text).Select(s => Spaces().Replace(s, " ").Trim()).Where(s => s.Length > 0).ToList();
            for (var s = 0; s < sentences.Count; s++)
            {
                var (sentence, ends) = (sentences[s], s < 2 || s == sentences.Count - 1);
                var rank = (byUser, text.Length <= ShortMessage) switch
                {
                    (true, true) when Encoding.UTF8.GetByteCount(sentence) < 12 => 5, // "Thank you!" Four Chinese letters say more than that
                    (true, true) when sentence[^1] is '?' or '\uFF1F' => 3,
                    (true, true) => m == 0 ? 0 : 1,
                    (true, false) => ends ? 4 : 6,
                    (false, _) => s == 0 ? 2 : ends ? 5 : 6,
                };
                if (rank < 6) all.Add((m, s, sentence.Length > LongSentence ? sentence[..(LongSentence - 3)] + "..." : sentence, rank));
            }
        }
        var (room, chosen, names) = (Longest(context), new List<(int Message, int Place, string Text, int Rank)>(), new HashSet<int>());
        foreach (var one in all.OrderBy(a => a.Rank).ThenByDescending(a => a.Message).ThenBy(a => a.Place))
        {
            var size = Encoding.UTF8.GetByteCount(one.Text) / 3 + 1 + (names.Contains(one.Message) ? 0 : 4); // with the name before it
            if (size > room) continue;
            room -= size;
            chosen.Add(one);
            names.Add(one.Message);
        }
        return string.Join('\n', chosen.GroupBy(c => c.Message).OrderBy(g => g.Key).Select(g => $"{said[g.Key].Who}: {string.Join(' ', g.OrderBy(c => c.Place).Select(c => c.Text))}"));
    }

    /// <summary>Where a sentence or a line ends. Not after a digit: "on the 12. of May", and not within "192.168.4.20".</summary>
    [GeneratedRegex(@"(?<=[^\d\s][.!?\u2026][""'\u201D\u00BB)]*)\s+|(?<=[\u3002\uFF01\uFF1F])\s*|\s*\n\s*")]
    private static partial Regex Sentence();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
