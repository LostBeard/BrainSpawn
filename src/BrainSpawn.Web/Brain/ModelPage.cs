using System.Text;
using System.Text.RegularExpressions;

namespace BrainSpawn.Web.Brain;

/// <summary>A model's page on Hugging Face: what its head says about it, and the text without the banners and badges, as Markdown.</summary>
/// <param name="Base">The model it was made from, "Qwen/Qwen3.5-0.8B".</param>
public sealed partial record ModelPage(string? Base, string Text)
{
    public static ModelPage Read(string readme)
    {
        readme = readme.ReplaceLineEndings("\n").TrimStart('\uFEFF', '\n', ' ');
        var head = "";
        if (readme.StartsWith("---\n") && readme.IndexOf("\n---", 3, StringComparison.Ordinal) is > 0 and var end)
        {
            head = readme[4..(end + 1)];
            readme = readme.IndexOf('\n', end + 1) is > 0 and var next ? readme[next..] : "";
        }
        var made = BaseModel().Match(head);
        return new(made.Success ? made.Groups[1].Value : null, Plain(readme));
    }

    /// <summary>Code stays as it is: what looks like HTML there is meant to be read.</summary>
    static string Plain(string text)
    {
        var plain = new StringBuilder();
        var parts = Fences().Split(text); // the text, a piece of code, the text, ...
        for (var i = 0; i < parts.Length; i++) plain.Append(i % 2 == 1 ? parts[i] : Cleaned(parts[i]));
        return Gaps().Replace(plain.ToString(), "\n\n").Trim();
    }

    static string Cleaned(string text)
    {
        text = Comments().Replace(text, "");
        text = Pictures().Replace(text, "");
        text = Badges().Replace(text, "");
        text = HtmlPictures().Replace(text, "");
        text = HtmlLinks().Replace(text, m => Tags().Replace(m.Groups[2].Value, "").Trim() is { Length: > 0 } words ? $"[{words}]({m.Groups[1].Value})" : "");
        text = HtmlHeadings().Replace(text, m => $"\n\n## {Tags().Replace(m.Groups[1].Value, "").Trim()}\n\n");
        text = Tags().Replace(text, "");
        return Indents().Replace(text, ""); // what was inside of a <div> would become code
    }

    [GeneratedRegex(@"^base_model:[ \t]*(?:\n[ \t]*-[ \t]*)?[""'\[]*(\w[\w.-]*/[\w.-]+)", RegexOptions.Multiline)] private static partial Regex BaseModel();
    [GeneratedRegex(@"(^```[\s\S]*?^```[^\n]*$)", RegexOptions.Multiline)] private static partial Regex Fences();
    [GeneratedRegex(@"<!--[\s\S]*?-->")] private static partial Regex Comments();
    [GeneratedRegex(@"!\[[^\]]*\]\([^)]*\)")] private static partial Regex Pictures();
    [GeneratedRegex(@"\[\s*\]\([^)]*\)")] private static partial Regex Badges();
    [GeneratedRegex(@"<img\b[^>]*>", RegexOptions.IgnoreCase)] private static partial Regex HtmlPictures();
    [GeneratedRegex(@"<a\b[^>]*?href\s*=\s*[""']([^""']+)[""'][^>]*>([\s\S]*?)</a>", RegexOptions.IgnoreCase)] private static partial Regex HtmlLinks();
    [GeneratedRegex(@"<h[1-6]\b[^>]*>([\s\S]*?)</h[1-6]>", RegexOptions.IgnoreCase)] private static partial Regex HtmlHeadings();
    [GeneratedRegex(@"</?(a|abbr|b|big|br|center|details|div|em|figcaption|figure|font|h[1-6]|hr|i|iframe|kbd|li|ol|p|picture|s|small|source|span|strong|sub|summary|sup|table|tbody|td|th|thead|tr|u|ul|video)\b[^>]*>", RegexOptions.IgnoreCase)] private static partial Regex Tags();
    [GeneratedRegex(@"^[ \t]+(?=[^\s*+\-\d])", RegexOptions.Multiline)] private static partial Regex Indents();
    [GeneratedRegex(@"\n[ \t]*\n(?:[ \t]*\n)+")] private static partial Regex Gaps();
}
