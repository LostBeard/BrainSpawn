using System.Text;
using System.Text.RegularExpressions;

namespace BrainSpawn.Brain;

/// <summary>
/// The text of Word, OpenDocument and PowerPoint files: they are ZIP files with XML in them, and it stands in paragraphs. Tables of Excel and its like: see <see cref="SheetText"/>.
/// </summary>
public sealed partial class OfficeText : OfficeXml
{
    readonly List<string> _pages = [];
    readonly StringBuilder _text = new();
    bool _taking, _open; // in a mark for text; an OpenDocument file, where the text stands in the paragraph itself
    int _paragraphs, _depth, _hidden; // around it: paragraphs of an OpenDocument file, as a footnote stands in one; tables and footnotes; something that is no text of the file

    public override int Length => _done + _text.Length;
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

    protected override bool Takes => _taking && _hidden == 0;
    protected override void Text(string text) => _text.Append(text);

    protected override void Mark(ReadOnlySpan<char> name, ReadOnlySpan<char> mark, bool closes, bool empty)
    {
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
