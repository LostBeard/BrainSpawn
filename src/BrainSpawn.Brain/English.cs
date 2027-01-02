namespace BrainSpawn.Brain;

/// <summary>Whether a text is in English. <see cref="ModelCatalogue.ForSearch"/> knows nothing else, and in other languages it finds worse than a comparison of words (Plans/files.md).</summary>
public static class English
{
    /// <summary>Small words that English needs all the time and its neighbours do not have: no "in", "was", "die" or "an", which are German, too.</summary>
    static readonly HashSet<string> Small =
    [
        "the", "of", "and", "is", "are", "were", "be", "been", "being", "to", "for", "from", "with", "by", "that", "this", "these", "those", "it", "its", "which", "what", "who", "whom", "whose", "how", "when",
        "where", "why", "does", "did", "do", "has", "have", "had", "can", "could", "would", "should", "will", "may", "must", "not", "or", "if", "than", "then", "there", "their", "they", "we", "our", "you",
        "your", "my", "his", "her", "she", "many", "much", "any", "about", "into", "other", "between", "during",
    ];

    /// <param name="text">A question, or some of a file. Of a long one the beginning is enough.</param>
    public static bool Is(string text)
    {
        const int Enough = 1000; // words
        var (words, small) = (0, 0);
        for (var i = 0; i < text.Length && words < Enough;)
        {
            if (!char.IsLetter(text[i])) { i++; continue; }
            var start = i;
            while (i < text.Length && char.IsLetter(text[i])) i++;
            words++;
            if (Small.Contains(text[start..i].ToLowerInvariant())) small++;
        }
        return small * 10 >= words && small > 0;
    }
}
