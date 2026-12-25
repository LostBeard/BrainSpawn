using System.Net;

namespace BrainSpawn.Brain;

/// <summary>
/// Goes through the XML of an office file once, in pieces as they are unpacked, and tells its marks and what stands between them.
/// It reads what office programs write, and is no XML reader for everything: one of those would make the web app larger for all who never add such a file.
/// </summary>
public abstract class OfficeXml
{
    const string Plain = "<![CDATA["; // what follows is text as it is
    const int LongestMark = 1 << 20; // no office program writes such a one

    string _rest = ""; // of the last piece: a mark that goes on in the next one

    /// <summary>How much text there is until now, in characters.</summary>
    public abstract int Length { get; }

    /// <summary>There was more, and it was left out: it is too long.</summary>
    public bool Stopped { get; set; }

    /// <summary>Whether what stands here is wanted.</summary>
    protected abstract bool Takes { get; }

    protected abstract void Text(string text);

    /// <param name="mark">With its attributes: see <see cref="Value"/>.</param>
    protected abstract void Mark(ReadOnlySpan<char> name, ReadOnlySpan<char> mark, bool closes, bool empty);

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
                Between(xml.AsSpan(at, kept - at));
                if (xml.Length - kept < LongestMark) _rest = xml[kept..];
                return;
            }
            Between(xml.AsSpan(at, next - at));
            at = end;
            if (plain && Takes) Text(xml[(next + Plain.Length)..(end - 3)]);
            if (xml[next + 1] == '!') continue;
            var mark = xml.AsSpan(next + 1, Math.Max(0, at - next - 2));
            var (closes, empty) = (mark.StartsWith("/"), mark.EndsWith("/"));
            var name = mark.Trim('/');
            if (name.IndexOfAny(" \t\r\n") is >= 0 and var blank) name = name[..blank];
            Mark(name, mark, closes, empty);

            int After(string what) => xml.IndexOf(what, next, StringComparison.Ordinal) is >= 0 and var found ? found + what.Length : -1;
        }
    }

    void Between(ReadOnlySpan<char> text)
    {
        if (text.Length > 0 && Takes) Text(WebUtility.HtmlDecode(text.ToString()));
    }

    /// <summary>The name without what stands before its colon: programs differ in that.</summary>
    protected static ReadOnlySpan<char> Local(ReadOnlySpan<char> name) => name[(name.LastIndexOf(':') + 1)..];

    /// <summary>What an attribute of a mark says, or null when it is not there.</summary>
    /// <param name="name">Without what stands before the colon.</param>
    protected static string? Value(ReadOnlySpan<char> mark, string name)
    {
        while (mark.IndexOf('=') is >= 0 and var sign)
        {
            var key = mark[..sign].TrimEnd();
            key = Local(key[(key.LastIndexOfAny(" \t\r\n") + 1)..]);
            mark = mark[(sign + 1)..].TrimStart();
            if (mark.Length == 0 || mark[0] is not ('"' or '\'') || mark[1..].IndexOf(mark[0]) is not (>= 0 and var end)) return null;
            if (key.SequenceEqual(name)) return WebUtility.HtmlDecode(mark.Slice(1, end).ToString());
            mark = mark[(end + 2)..];
        }
        return null;
    }
}
