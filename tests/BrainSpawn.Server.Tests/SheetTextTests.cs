using BrainSpawn.Brain;

namespace BrainSpawn.Server.Tests;

/// <summary>What is read out of the tables of Excel and OpenDocument files.</summary>
public class SheetTextTests
{
    const string Office = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

    /// <summary>In pieces of the size given: what is unpacked ends anywhere.</summary>
    static SheetText Read(Dictionary<string, string> parts, int size = int.MaxValue)
    {
        var tables = new SheetText();
        foreach (var (part, into, most) in tables.Excel(parts.Keys))
            foreach (var piece in parts[part].Chunk(size))
            {
                into.Add(new(piece));
                if (into.Length <= most) continue;
                into.Stopped = true;
                break;
            }
        return tables;
    }

    static SheetText ReadOpen(string xml, int size = int.MaxValue)
    {
        var tables = new SheetText();
        var into = tables.OpenDocument();
        foreach (var piece in xml.Chunk(size)) into.Add(new(piece));
        tables.End();
        return tables;
    }

    static Dictionary<string, string> Book(string sheets, string words = "", string styles = "", string book = "", params string[] tables)
    {
        var parts = new Dictionary<string, string>
        {
            ["xl/workbook.xml"] = $"<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\r\n<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"{Office}\">{book}<sheets>{sheets}</sheets></workbook>",
            ["xl/_rels/workbook.xml.rels"] = $"<Relationships><Relationship Id=\"rId9\" Type=\"{Office}/styles\" Target=\"styles.xml\"/><Relationship Id=\"rId8\" Type=\"{Office}/sharedStrings\" Target=\"/xl/sharedStrings.xml\"/>"
                + $"<Relationship Id=\"rId7\" Type=\"{Office}/chartsheet\" Target=\"chartsheets/sheet1.xml\"/>" + string.Concat(tables.Select((_, i) => $"<Relationship Target=\"worksheets/sheet{i + 1}.xml\" Type=\"{Office}/worksheet\" Id=\"rId{i + 1}\"/>")) + "</Relationships>",
            ["xl/styles.xml"] = $"<styleSheet>{styles}</styleSheet>",
            ["xl/sharedStrings.xml"] = $"<sst>{words}</sst>",
            ["xl/chartsheets/sheet1.xml"] = "<chartsheet/>",
        };
        for (var i = 0; i < tables.Length; i++) parts[$"xl/worksheets/sheet{i + 1}.xml"] = $"<worksheet>{tables[i]}</worksheet>";
        return parts;
    }

    static Dictionary<string, string> Costs() => Book(
        "<sheet name=\"Costs &amp; more\" sheetId=\"1\" r:id=\"rId1\"/><sheet name=\"Chart\" sheetId=\"5\" r:id=\"rId7\"/><sheet name=\"Old\" sheetId=\"2\" state=\"hidden\" r:id=\"rId2\"/><sheet name=\"Empty\" sheetId=\"3\" r:id=\"rId3\"/><sheet name=\"Notes\" sheetId=\"4\" r:id=\"rId4\"/>",
        "<si><t>What</t></si><si><t xml:space=\"preserve\">Due </t></si><si><r><rPr><b/></rPr><t>Re</t></r><r><t>nt &lt;flat&gt;</t></r></si><si><t>\u6771\u4EAC</t><rPh sb=\"0\" eb=\"2\"><t>\u30C8\u30A6\u30AD\u30E7\u30A6</t></rPh><phoneticPr fontId=\"1\"/></si><si><t/></si><si/><si><t>Two_x000D_\nlines</t></si>",
        "<numFmts count=\"2\"><numFmt numFmtId=\"164\" formatCode=\"#,##0.00\\ &quot;\u20AC&quot;\"/><numFmt numFmtId=\"165\" formatCode=\"dd/mm/yyyy\\ hh:mm\"/></numFmts><cellStyleXfs count=\"1\"><xf numFmtId=\"14\"/></cellStyleXfs>"
            + "<cellXfs count=\"5\"><xf numFmtId=\"0\"/><xf numFmtId=\"14\" applyNumberFormat=\"1\"><alignment horizontal=\"left\"/></xf><xf numFmtId=\"164\"/><xf numFmtId=\"9\"/><xf numFmtId=\"165\"/></cellXfs><dxfs><dxf><numFmt numFmtId=\"164\" formatCode=\"0\"/></dxf></dxfs>",
        "",
        "<dimension ref=\"B2:F9\"/><sheetData>"
            + "<row r=\"2\" spans=\"2:6\"><c r=\"B2\" t=\"s\"><v>0</v></c><c r=\"C2\" t=\"s\"><v>1</v></c><c r=\"D2\" t=\"inlineStr\"><is><t>Price</t></is></c><c r=\"E2\" t=\"str\"><f>\"Ta\"&amp;\"x\"</f><v>Tax</v></c><c r=\"F2\" s=\"1\"/></row>"
            + "<row r=\"3\"><c r=\"B3\" t=\"s\"><v>2</v></c><c r=\"C3\" s=\"1\"><v>46381</v></c><c r=\"D3\" s=\"2\"><f>900.5*2</f><v>1801</v></c><c r=\"E3\" s=\"3\"><v>0.19</v></c></row>"
            + "<row r=\"4\"/><row r=\"5\"><c r=\"B5\" t=\"s\"><v>4</v></c></row>"
            + "<row r=\"6\"><c r=\"C6\" s=\"4\"><v>46381.604166666664</v></c><c r=\"E6\" t=\"b\"><v>1</v></c><c r=\"F6\" t=\"e\"><v>#DIV/0!</v></c></row>"
            + "<row r=\"7\"><c r=\"B7\" t=\"s\"><v>3</v></c><c r=\"D7\"><v>0.30000000000000004</v></c></row>"
            + "<row r=\"8\"><c r=\"B8\" t=\"s\"><v>6</v></c></row></sheetData><conditionalFormatting><cfRule><formula>1</formula></cfRule></conditionalFormatting>",
        "<sheetData><row r=\"1\"><c r=\"A1\"><v>1</v></c></row></sheetData>", "<sheetData/>", "<sheetData><row><c><v>1</v></c><c/><c t=\"d\"><v>2026-12-25T10:00:00</v></c></row></sheetData>");

    static readonly string[] CostsRead = ["What | Due | Price | Tax\nRent <flat> | 2026-12-25 | 1801.00 \u20AC | 19%\n | 2026-12-25 14:30 |  | TRUE | #DIV/0!\n\u6771\u4EAC |  | 0.3\nTwo lines", "1 |  | 2026-12-25 10:00:00"];

    [Fact]
    public void A_table_shows_what_Excel_shows()
    {
        for (var size = 1; size <= 40; size++)
        {
            var read = Read(Costs(), size == 40 ? int.MaxValue : size);
            Assert.Equal(["Costs & more", "Notes"], read.Names); // no chart, and nothing that is hidden or empty
            Assert.Equal(CostsRead, read.Pages);
            Assert.False(read.Cut);
        }
    }

    /// <summary>Microsoft's own library for these files writes "x:" before every name.</summary>
    [Fact]
    public void Other_programs_write_the_same_in_other_words()
    {
        var parts = Costs().ToDictionary(p => p.Key, p => p.Key.EndsWith(".rels", StringComparison.Ordinal) ? p.Value : System.Text.RegularExpressions.Regex.Replace(p.Value, "<(/?)(?=[a-zA-Z])", "<$1x:"));
        Assert.Equal(CostsRead, Read(parts).Pages);
        Assert.Equal(CostsRead, Read(Costs().ToDictionary(p => p.Key, p => p.Key == "xl/worksheets/sheet1.xml" ? p.Value.Replace("<dimension ref=\"B2:F9\"/>", "") : p.Value)).Pages);
        // Without a list of words and without formats.
        var plain = Book("<sheet name='One' sheetId='1' r:id='rId1'/>", tables: "<sheetData><row><c t='inlineStr'><is><t>a</t></is></c><c><v>2.50</v></c></row></sheetData>");
        plain.Remove("xl/styles.xml");
        plain.Remove("xl/sharedStrings.xml");
        Assert.Equal(["a | 2.5"], Read(plain).Pages);
    }

    [Fact]
    public void Too_much_is_cut_and_said()
    {
        var row = "<row><c t=\"inlineStr\"><is><t>" + new string('a', 1000) + "</t></is></c></row>";
        var read = Read(Book("<sheet name=\"A\" r:id=\"rId1\"/><sheet name=\"B\" r:id=\"rId2\"/>", tables: ["<sheetData>" + string.Concat(Enumerable.Repeat(row, 3100)) + "</sheetData>", "<sheetData>" + row + "</sheetData>"]), 10_000);
        Assert.True(read.Cut);
        Assert.Equal(["A"], read.Names);
        Assert.InRange(read.Pages[0].Length, 2_990_000, 3_010_000);
        // A word that is not there: up to it all is right, and what follows would have holes.
        read = Read(Book("<sheet name=\"A\" r:id=\"rId1\"/>", "<si><t>one</t></si>", tables: "<sheetData><row><c t=\"s\"><v>0</v></c></row><row><c t=\"s\"><v>1</v></c><c><v>5</v></c></row></sheetData>"));
        Assert.Equal((true, "one"), (read.Cut, read.Pages[0]));
    }

    [Fact]
    public void OpenDocument_tables()
    {
        const string Tables = "<office:document-content><office:automatic-styles><style:style style:name=\"ta1\" style:family=\"table\"><style:table-properties table:display=\"true\"/></style:style><style:style style:name=\"ta2\"><style:table-properties table:display=\"false\"/></style:style></office:automatic-styles>"
            + "<office:body><office:spreadsheet><table:table table:name=\"Costs\" table:style-name=\"ta1\"><table:table-column table:number-columns-repeated=\"16384\"/>"
            + "<table:table-row table:number-rows-repeated=\"2\"><table:table-cell table:number-columns-repeated=\"16384\"/></table:table-row>"
            + "<table:table-row><table:table-cell/><table:table-cell office:value-type=\"string\"><text:p>What<text:s/>is</text:p></table:table-cell><table:table-cell table:number-columns-repeated=\"2\"/><table:table-cell><text:p>Due</text:p><text:p>on</text:p></table:table-cell><table:table-cell table:number-columns-repeated=\"16379\"/></table:table-row>"
            + "<table:table-row table:number-rows-repeated=\"3\"><table:table-cell/><table:table-cell table:number-columns-repeated=\"3\" office:value-type=\"float\" office:value=\"5\"><office:annotation><text:p>a remark</text:p></office:annotation><text:p>5,00 \u20AC</text:p></table:table-cell>"
            + "<table:table-cell office:value-type=\"date\" office:date-value=\"2026-12-25\"><text:p>25.12.26</text:p></table:table-cell></table:table-row><table:table-row table:number-rows-repeated=\"1048570\"><table:table-cell table:number-columns-repeated=\"16384\"/></table:table-row></table:table>"
            + "<table:table table:name=\"Hidden\" table:style-name=\"ta2\"><table:table-row><table:table-cell><text:p>x</text:p></table:table-cell></table:table-row></table:table><table:table table:name=\"Two\"><table:table-row><table:table-cell><text:p>y</text:p></table:table-cell></table:table-row></table:table>"
            + "</office:spreadsheet></office:body></office:document-content>";
        const string Row = "5,00 \u20AC | 5,00 \u20AC | 5,00 \u20AC | 2026-12-25";
        for (var size = 1; size <= 20; size++)
        {
            var read = ReadOpen(Tables, size);
            Assert.Equal(["Costs", "Two"], read.Names);
            Assert.Equal([$"What is |  |  | Due on\n{Row}\n{Row}\n{Row}", "y"], read.Pages);
        }
    }

    /// <summary>As Excel shows them, in its English.</summary>
    [Theory]
    [InlineData("0.1", 0, null, "0.1")]
    [InlineData("0.30000000000000004", 0, null, "0.3")]
    [InlineData("0.33333333333333331", 0, "General", "0.333333333")]
    [InlineData("1.2345E-7", 0, null, "0.00000012345")]
    [InlineData("1234567890123", 0, null, "1234567890123")]
    [InlineData("1E+30", 0, null, "1E+30")]
    [InlineData("-3.14159", 2, null, "-3.14")]
    [InlineData("1.005", 2, null, "1.01")]
    [InlineData("-0.001", 2, null, "0.00")]
    [InlineData("0.19", 9, null, "19%")]
    [InlineData("0.1925", 10, null, "19.25%")]
    [InlineData("1234.5", 4, null, "1234.50")]
    [InlineData("12.5", 164, "#,##0.00\\ [$\u20AC-407]", "12.50 \u20AC")]
    [InlineData("-12.5", 164, "_(\"$\"* #,##0.00_);_(\"$\"* \\(#,##0.00\\);_(\"$\"* \"-\"??_);_(@_)", "-$12.50")]
    [InlineData("-12.5", 164, "#,##0.00\\ \"\u20AC\";[Red]\\-#,##0.00\\ \"\u20AC\"", "-12.50 \u20AC")]
    [InlineData("12.5", 164, "0.0##\" kg\"", "12.5 kg")]
    [InlineData("12500000", 164, "0.0,,\"M\"", "12.5M")]
    [InlineData("5", 164, "General\" pcs\"", "5 pcs")]
    [InlineData("0.25", 12, null, "0.25")]
    [InlineData("0.25", 164, "# ?/?", "0.25")]
    [InlineData("1500", 164, "[<1000]0;0.0,\"k\"", "1500")]
    [InlineData("1500", 11, null, "1500")]
    [InlineData("1067", 164, "00000", "01067")]
    [InlineData("5551234", 164, "000\\-0000", "555-1234")]
    [InlineData("4955512345", 164, "[<=9999999]###\\-####;\\(###\\)\\ ###\\-####", "4955512345")]
    [InlineData("4955512345", 164, "\\(000\\)\\ 000\\-0000", "(495) 551-2345")]
    [InlineData("1234567.5", 164, "#\\ ##0.00", "1234567.50")]
    [InlineData("7", 164, "\"No. \"000", "No. 007")]
    [InlineData("46381", 14, null, "2026-12-25")]
    [InlineData("46381", 164, "[$-F800]dddd\\,\\ mmmm\\ dd\\,\\ yyyy", "2026-12-25")]
    [InlineData("46381", 17, null, "2026-12-25")]
    [InlineData("46381", 164, "mmmm", "2026-12-25")]
    [InlineData("46381.604166666664", 22, null, "2026-12-25 14:30")]
    [InlineData("46381.999999", 164, "m/d/yy h:mm", "2026-12-26 00:00")]
    [InlineData("0.604166666666667", 164, "h:mm AM/PM", "14:30")]
    [InlineData("0.60421296296296301", 21, null, "14:30:04")]
    [InlineData("1.5625", 46, null, "37:30:00")]
    [InlineData("1.5625", 164, "[hh]:mm", "37:30")]
    [InlineData("0.0034722222222222", 164, "[mm]:ss", "0:05:00")]
    [InlineData("0.0034722222222222", 45, null, "00:05:00")]
    [InlineData("1", 14, null, "1900-01-01")]
    [InlineData("59", 14, null, "1900-02-28")]
    [InlineData("60", 14, null, "60")]
    [InlineData("61", 14, null, "1900-03-01")]
    [InlineData("-1", 14, null, "-1")]
    [InlineData("2958465", 14, null, "9999-12-31")]
    [InlineData("99999999", 14, null, "99999999")]
    [InlineData("not a number", 14, null, "not a number")]
    [InlineData("5", 164, "\"never closed", "5")]
    [InlineData("5", 164, "", "5")]
    public void Numbers_look_as_in_the_table(string number, int id, string? code, string shown) => Assert.Equal(shown, NumberFormat.Of(id, code).Show(number));

    [Fact]
    public void Old_files_of_a_Mac_count_from_1904()
    {
        Assert.Equal("2026-12-25", NumberFormat.Of(14, null).Show("44919", from1904: true));
        var book = Book("<sheet name=\"A\" r:id=\"rId1\"/>", styles: "<cellXfs><xf numFmtId=\"14\"/></cellXfs>", book: "<workbookPr date1904=\"1\"/>", tables: "<sheetData><row><c s=\"0\"><v>44919</v></c></row></sheetData>");
        Assert.Equal(["2026-12-25"], Read(book).Pages);
    }

    /// <summary>Whatever is in a file, it comes to an end and nothing is thrown.</summary>
    [Fact]
    public void Damaged_files_do_no_harm()
    {
        var good = Costs();
        foreach (var part in good.Keys)
            for (var i = 0; i <= good[part].Length; i += 3)
            {
                Read(new(good) { [part] = good[part][..i] });
                Read(new(good) { [part] = good[part][i..] });
            }
        Assert.Empty(Read(new() { ["xl/workbook.xml"] = "" }).Pages);
        Assert.Empty(ReadOpen("</table:table></table:table-row><table:table-cell><text:p>x</text:p></table:table-cell>").Pages);
        Assert.Equal(["1 | 2"], Read(Book("<sheet name=\"A\" r:id=\"rId1\"/>", tables: "<sheetData><row><c r=\"ZZZZZZZZ1\"><v>1</v></c><c r=\"\" s=\"-7\"><v>2</v></c></row></sheetData>")).Pages);
        Assert.True(Read(Book("<sheet name=\"A\" r:id=\"rId1\"/>", tables: "<sheetData><row><c r=\"A1\"><v>1</v></c><c r=\"XFD1\"><v>2</v></c></row></sheetData>")).Pages[0].Length < 400);
    }
}
