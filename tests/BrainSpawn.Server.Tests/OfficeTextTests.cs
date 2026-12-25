using BrainSpawn.Brain;

namespace BrainSpawn.Server.Tests;

/// <summary>The text in the XML of office files, as the programs write it.</summary>
public class OfficeTextTests
{
    /// <summary>In one piece, and then in small ones of every size up to 20: what is unpacked ends anywhere.</summary>
    static List<string> Pages(string xml)
    {
        var whole = new OfficeText();
        whole.Add(xml);
        var pages = whole.End();
        for (var size = 1; size <= 20; size++)
        {
            var parts = new OfficeText();
            foreach (var part in xml.Chunk(size)) parts.Add(new(part));
            Assert.Equal(pages, parts.End());
        }
        return pages;
    }

    const string Word = "<?xml version=\"1.0\"?><!-- a <w:t>note</w:t> --><w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body>";

    [Fact]
    public void Word_paragraphs_tables_and_pages()
    {
        var pages = Pages(Word
            + "<w:p><w:pPr><w:tabs><w:tab w:val=\"left\" w:pos=\"720\"/></w:tabs></w:pPr><w:r><w:t>Rent &amp; </w:t></w:r><w:r><w:rPr><w:b/></w:rPr><w:t xml:space=\"preserve\">costs &#8364;5 </w:t></w:r></w:p>"
            + "<w:p/><w:p><w:r><w:t>One</w:t><w:tab/><w:t>two</w:t><w:br/><w:t>three</w:t></w:r><w:del><w:r><w:delText>deleted</w:delText></w:r></w:del><w:r><w:instrText>PAGE</w:instrText><w:t/></w:r></w:p>"
            + "<w:tbl><w:tr><w:tc><w:p><w:r><w:t>Name</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>Zo\u00EB</w:t></w:r></w:p><w:p><w:r><w:t>Mia</w:t></w:r></w:p></w:tc></w:tr><w:tr><w:tc><w:p><w:r><w:t>Town</w:t></w:r></w:p></w:tc></w:tr></w:tbl>"
            + "<w:p><w:r><w:lastRenderedPageBreak/><w:t>Second page <![CDATA[1 < 2]]></w:t></w:r></w:p></w:body></w:document>");
        Assert.Equal(["Rent & costs \u20AC5\nOne\ttwo\nthree\nName | Zo\u00EB Mia |\nTown |", "Second page "], pages.Select(p => p.Replace("1 < 2", "")));
        Assert.EndsWith("1 < 2", pages[1]); // what is written as it is, with its sign
    }

    [Fact]
    public void OpenDocument_and_slides()
    {
        Assert.Equal(["Title\nA b  c\nCell | 2 |"], Pages("<office:document-content xmlns:office=\"urn:oasis:names:tc:opendocument:xmlns:office:1.0\"><office:body><office:text>"
            + "<text:tracked-changes><text:p>deleted</text:p></text:tracked-changes><text:h>Title</text:h><text:p>A <text:span>b</text:span><text:s/> c<office:annotation><text:p>a remark</text:p></office:annotation></text:p>"
            + "<table:table><table:table-column/><table:table-row><table:table-cell><text:p>Cell</text:p></table:table-cell><table:table-cell><text:p>2</text:p></table:table-cell></table:table-row></table:table></office:text></office:body></office:document-content>"));
        Assert.Equal(["Before (A note. Of two.) and after.\nThe first", "page goes on.\nNext"], Pages("<office:document-content><text:p>Before<text:note><text:note-citation>1</text:note-citation><text:note-body><text:p>A note.</text:p><text:p>Of two.</text:p></text:note-body></text:note> and after.</text:p>"
            + "<text:p>The first <text:soft-page-break/>page goes on.</text:p><text:p/><text:p>Next</text:p></office:document-content>"));
        Assert.Equal(["One", "Two"], Pages("<office:document-content><draw:page><draw:frame><text:p>One</text:p></draw:frame><presentation:notes><text:p>Say hello</text:p></presentation:notes></draw:page><draw:page><text:p>Two</text:p></draw:page></office:document-content>"));
        Assert.Equal(["Our plan\nFirst\nSecond"], Pages("<p:sld><p:sp><p:txBody><a:p><a:r><a:t>Our plan</a:t></a:r></a:p></p:txBody></p:sp><p:sp><a:p><a:r><a:t>First</a:t></a:r></a:p><a:p><a:r><a:t>Second</a:t></a:r><a:endParaRPr/></a:p></p:sp></p:sld>"));
    }

    [Fact]
    public void The_parts_come_in_their_order_and_nothing_else_is_taken_for_an_office_file()
    {
        Assert.Equal(["word/document.xml", "word/footnotes.xml", "word/endnotes.xml"], OfficeText.PartsOf(["word/endnotes.xml", "word/styles.xml", "word/document.xml", "word/footnotes.xml"]));
        Assert.Equal(["ppt/slides/slide1.xml", "ppt/slides/slide2.xml", "ppt/slides/slide10.xml"], OfficeText.PartsOf(["ppt/slides/slide10.xml", "ppt/slides/slide2.xml", "ppt/slides/_rels/slide1.xml.rels", "ppt/slides/slide1.xml"]));
        Assert.Equal(["content.xml"], OfficeText.PartsOf(["mimetype", "content.xml"]));
        Assert.Empty(OfficeText.PartsOf(["a.txt", "content.xml"]));
    }

    /// <summary>Whatever is in a file, it comes to an end and nothing is thrown.</summary>
    [Fact]
    public void Damaged_files_do_no_harm()
    {
        var good = Word + "<w:p><w:r><w:t>Some &lt;text&gt;</w:t></w:r></w:p><!-- x --><w:tbl><w:tr><w:tc><w:p/></w:tc></w:tr></w:tbl></w:body></w:document>";
        for (var i = 0; i <= good.Length; i++)
        {
            Pages(good[..i]);
            Pages(good[i..]);
        }
        Assert.Equal([""], Pages(""));
        Assert.Equal(["|"], Pages("<><//><![x>&#99999999;</w:tc></w:tbl></w:tbl><!><![CDATA[<!--"));
    }
}
