using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace BrainSpawn.Brain;

/// <summary>
/// The text of Word, OpenDocument and PowerPoint files: they are ZIP files with XML in them. This goes through the XML once, in pieces as they are unpacked, and takes what stands between the marks for text.
/// It reads what office programs write, and is no XML reader for everything: one of those would make the web app larger for all who never add such a file.
/// </summary>
public sealed partial class OfficeText
{
    const string Plain = "<![CDATA["; // what follows is text as it is
    const int LongestMark = 1 << 20; // no office program writes such a one

    readonly List<string> _pages = [];
    readonly StringBuilder _text = new();
    string _rest = ""; // of the last piece: a mark that goes on in the next one
    bool _taking, _open; // in a mark for text; an OpenDocument file, where the text stands in the paragraph itself
    int _paragraphs, _depth, _hidden; // around it: paragraphs of an OpenDocument file, as a footnote stands in one; tables and footnotes; something that is no text of the file

    /// <summary>How much text there is until now, in characters.</summary>
    public int Length => _done + _text.Length;
    int _done;

    /// <summary>Which files in the ZIP file have the text, in their order. Empty: it is none of these.</summary>
    public static IReadOnlyList<string> PartsOf(IReadOnlyCollection<string> names)
    {
        if (names.Contains("word/document.xml")) return ["word/document.xml", .. names.Where(n => n is "word/footnotes.xml" or "word/endnotes.xml").Order(StringComparer.Ordinal).Reverse()];
        if (names.Contains("content.xml") && names.Contains("mimetype")) return ["content.xml"];
        return [.. names.Select(n => (Name: n, Match: Slide().Match(n))).Where(n => n.Match.Success).OrderBy(n => int.Parse(n.Match.Groups[1].ValueSpan)).Select(n => n.Name)];
    }

    /// <summary>The pages. A slide is one. Word notes where its pages ended when it saved the file last; other programs do not, and then all of it is one.</summary>
    public List<string> End()
    {
        if (_pages.Count == 0 || _text.Length > 0) Page();
        return _pages;
    }

    public void Add(string piece)
    {
        var xml = _rest + piece;
        _rest = "";
        var at = 0;
        while (at < xml.Length)
        {
            var next = xml.IndexOf('<', at);
            var plain = next >= 0 && string.CompareOrdinal(xml, next, Plain, 0, Plain.Length) == 0;
            var end = next < 0 || xml.Length - next < Plain.Length && Plain.StartsWith(xml[next..], StringComparison.Ordinal) ? -1 : plain ? After("]]>") : string.CompareOrdinal(xml, next, "<!--", 0, 4) == 0 ? After("-->") : After(">");
            if (end < 0) // it goes on in the next piece, from the mark or, without one, from the last sign written as "&amp;"
            {
                var kept = next >= 0 ? next : xml.LastIndexOf('&') is var sign && sign >= at && xml.Length - sign < 12 ? sign : xml.Length;
                Take(xml.AsSpan(at, kept - at));
                if (xml.Length - kept < LongestMark) _rest = xml[kept..];
                return;
            }
            Take(xml.AsSpan(at, next - at));
            at = end;
            if (plain && _taking && _hidden == 0) _text.Append(xml, next + Plain.Length, end - 3 - next - Plain.Length);
            if (xml[next + 1] == '!') continue;
            var mark = xml.AsSpan(next + 1, Math.Max(0, at - next - 2));
            var (closes, empty) = (mark.StartsWith("/"), mark.EndsWith("/"));
            var name = mark.Trim('/');
            if (name.IndexOfAny(" \t\r\n") is >= 0 and var blank) name = name[..blank];
            switch (name)
            {
                case "w:t" or "a:t": _taking = !closes && !empty; break;
                case "office:document-content": _open = true; break;
                case "text:p" or "text:h" when _open:
                    _paragraphs = Math.Max(0, _paragraphs + (closes ? -1 : empty ? 0 : 1));
                    _taking = _paragraphs > 0;
                    if (closes) Paragraph();
                    break;
                case "w:p" or "a:p" when closes: Paragraph(); break;
                case "w:tbl" or "a:tbl" or "table:table": _depth = Math.Max(0, _depth + (closes ? -1 : empty ? 0 : 1)); break;
                case "w:tc" or "a:tc" or "table:table-cell" when closes: _text.Append("| "); break;
                case "w:tr" or "a:tr" or "table:table-row" when closes: Line(); break;
                case "w:tab" or "text:tab" or "text:s": if (_taking || !_open && !mark.Contains("w:val", StringComparison.Ordinal)) _text.Append(name is "text:s" ? ' ' : '\t'); break; // with a value it says where tabs are
                case "w:br" or "w:cr" or "a:br" or "text:line-break": Line(); break;
                case "w:lastRenderedPageBreak" or "text:soft-page-break": Page(); break;
                case "draw:page" when closes: Page(); break;
                case "text:note-body" when !empty:
                    _depth = Math.Max(0, _depth + (closes ? -1 : 1));
                    if (closes) while (_text.Length > 0 && _text[^1] == ' ') _text.Length--;
                    _text.Append(closes ? ")" : " (");
                    break;
                case "office:annotation" or "text:tracked-changes" or "text:note-citation" or "presentation:notes" or "mc:Fallback": _hidden = Math.Max(0, _hidden + (closes ? -1 : empty ? 0 : 1)); break; // remarks, what was deleted, the number of a footnote, and the same once more for old programs
            }

            int After(string what) => xml.IndexOf(what, next, StringComparison.Ordinal) is >= 0 and var found ? found + what.Length : -1;
        }
    }

    void Take(ReadOnlySpan<char> text)
    {
        if (_taking && _hidden == 0 && text.Length > 0) _text.Append(WebUtility.HtmlDecode(text.ToString()));
    }

    void Paragraph()
    {
        if (_depth > 0) _text.Append(' '); // a row of a table stays one line
        else Line();
    }

    void Line()
    {
        while (_text.Length > 0 && _text[^1] is ' ' or '\t') _text.Length--;
        if (_text.Length > 0 && _text[^1] != '\n') _text.Append('\n');
    }

    void Page()
    {
        Line();
        _pages.Add(_text.ToString().Trim());
        _done += _pages[^1].Length;
        _text.Clear();
    }

    [GeneratedRegex(@"^ppt/slides/slide(\d{1,6})\.xml$")]
    private static partial Regex Slide();
}
