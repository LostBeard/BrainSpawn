using System.Runtime.CompilerServices;
using Markdig;
using Markdig.Renderers;
using Markdig.Renderers.Html;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using Microsoft.AspNetCore.Components;

namespace BrainSpawn.Web.Chat;

/// <summary>
/// Turns a model's Markdown into HTML that is safe to show. A model can be talked into writing anything, so its own HTML is shown as text, links only
/// lead to websites, and pictures become links: loading one from an address the model chose would tell that website what was said.
/// </summary>
public static partial class Markdown
{
    // A model that starts a new line means one, as in a list of fruits without marks. Markdown itself would put them all in one line.
    static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder().DisableHtml().UseSoftlineBreakAsHardlineBreak().UsePipeTables().UseEmphasisExtras().UseAutoLinks().Use<FormulaExtension>().Build();

    /// <summary>The page is drawn many times a second while an answer comes, with all messages of the chat. Those that are complete are the same strings each time, so each is read once. Kept as long as the text itself.</summary>
    static readonly ConditionalWeakTable<string, object> Known = [];

    public static MarkupString Render(string text) => (MarkupString)Known.GetValue(text, static t => Read(t));

    /// <summary>A part of a text: a whole block of code with its language ("" when none is named), or everything between two of them.</summary>
    public sealed record Piece(MarkupString Html, string? Code = null, string Language = "");

    static readonly ConditionalWeakTable<string, List<Piece>> KnownPieces = [];

    /// <summary>The same as <see cref="Render"/>, with the blocks of code apart, so that they can have buttons. Code within a list or a quotation stays where it is.</summary>
    public static IReadOnlyList<Piece> Pieces(string text) => KnownPieces.GetValue(text, static t =>
    {
        var document = Safe(t);
        if (!document.Any(block => block is FencedCodeBlock)) return [new(Render(t))];
        var (pieces, between) = (new List<Piece>(), new StringWriter());
        var renderer = Writer(between);
        foreach (var block in document)
        {
            if (block is not FencedCodeBlock code) { renderer.Render(block); continue; }
            Close();
            pieces.Add(new(default, code.Lines.ToString(), code.Info ?? ""));
        }
        Close();
        return pieces;

        void Close()
        {
            renderer.Writer.Flush();
            if (between.ToString() is { Length: > 0 } html) pieces.Add(new(new MarkupString(html)));
            renderer = Writer(between = new());
        }

        static HtmlRenderer Writer(StringWriter into)
        {
            var renderer = new HtmlRenderer(into);
            Pipeline.Setup(renderer);
            return renderer;
        }
    });

    static MarkupString Read(string text) => new(Safe(text).ToHtml(Pipeline));

    static MarkdownDocument Safe(string text)
    {
        var document = Markdig.Markdown.Parse(text, Pipeline);
        foreach (var link in document.Descendants<LinkInline>().ToList())
        {
            link.IsImage = false;
            if (!IsWebsite(link.GetDynamicUrl?.Invoke() ?? link.Url)) { link.GetDynamicUrl = null; link.Url = null; continue; }
            var attributes = link.GetAttributes();
            attributes.AddPropertyIfNotExist("target", "_blank");
            attributes.AddPropertyIfNotExist("rel", "noopener noreferrer");
        }
        foreach (var link in document.Descendants<AutolinkInline>().ToList())
            if (link.IsEmail || !IsWebsite(link.Url)) link.ReplaceBy(new LiteralInline(link.Url));
            else { link.GetAttributes().AddPropertyIfNotExist("target", "_blank"); link.GetAttributes().AddPropertyIfNotExist("rel", "noopener noreferrer"); }
        return document;
    }

    /// <summary>Whether there is anything to see of it yet. An answer often begins with the mark of a heading or of bold text, and the word comes later.</summary>
    public static bool Shows(string text) => Markdig.Markdown.Parse(text, Pipeline).Descendants().Any(piece => piece switch
    {
        LiteralInline literal => literal.Content.ToString().Any(c => !char.IsWhiteSpace(c) && !"#*_~`>|-+=$\\".Contains(c)),
        CodeInline or FormulaInline or AutolinkInline => true,
        CodeBlock code => code.Lines.Count > 0 && code.Lines.ToString().Trim().Length > 0,
        _ => false,
    });

    const int LongestPart = 220;

    /// <summary>What is read aloud of it, a few sentences at a time. Code, formulas and addresses are left out: letter by letter they tell nobody anything.</summary>
    public static List<string> Spoken(string text)
    {
        var parts = new List<string>();
        foreach (var block in Markdig.Markdown.Parse(text, Pipeline).Descendants<LeafBlock>())
        {
            if (block.Inline is not { } inline) continue; // code and formulas on their own have none
            var said = new System.Text.StringBuilder();
            foreach (var piece in inline.Descendants())
                said.Append(piece switch
                {
                    LiteralInline literal => literal.Content.ToString(),
                    CodeInline code => code.Content,
                    HtmlEntityInline entity => entity.Transcoded.ToString(),
                    LineBreakInline => " ",
                    FormulaInline formula when formula.Tex.All(c => char.IsLetterOrDigit(c) || " .,+=%".Contains(c)) => formula.Tex,
                    _ => "",
                });
            parts.AddRange(Sentences(Gaps().Replace(Addresses().Replace(said.ToString(), ""), " ").Trim()));
        }
        return parts;
    }

    static IEnumerable<string> Sentences(string text)
    {
        var part = "";
        foreach (var sentence in SentenceEnds().Split(text).Where(s => s.Any(char.IsLetterOrDigit)))
        {
            if (part.Length > 0 && part.Length + sentence.Length >= LongestPart) { yield return part; part = ""; }
            part = part.Length == 0 ? sentence.Trim() : part + " " + sentence.Trim();
        }
        if (part.Length > 0) yield return part;
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"(?<=[.!?\u2026][""')\u201D]?)\s+|(?<=[\u3002\uFF01\uFF1F])")]
    private static partial System.Text.RegularExpressions.Regex SentenceEnds();

    [System.Text.RegularExpressions.GeneratedRegex(@"https?://\S+")]
    private static partial System.Text.RegularExpressions.Regex Addresses();

    [System.Text.RegularExpressions.GeneratedRegex(@"\s+")]
    private static partial System.Text.RegularExpressions.Regex Gaps();

    static bool IsWebsite(string? url) => Uri.TryCreate(url, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp);
}
