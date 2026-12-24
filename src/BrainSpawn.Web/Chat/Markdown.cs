using Markdig;
using Markdig.Renderers.Html;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using Microsoft.AspNetCore.Components;

namespace BrainSpawn.Web.Chat;

/// <summary>
/// Turns a model's Markdown into HTML that is safe to show. A model can be talked into writing anything, so its own HTML is shown as text, links only
/// lead to websites, and pictures become links: loading one from an address the model chose would tell that website what was said.
/// </summary>
public static class Markdown
{
    static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder().DisableHtml().UsePipeTables().UseEmphasisExtras().UseAutoLinks().Use<FormulaExtension>().Build();

    public static MarkupString Render(string text)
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
        return new MarkupString(document.ToHtml(Pipeline));
    }

    static bool IsWebsite(string? url) => Uri.TryCreate(url, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp);
}
