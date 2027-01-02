using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Microsoft.Playwright;

namespace BrainSpawn.Web.Tests;

/// <summary>Files in a chat: they are read in the page, and each question brings what fits from them.</summary>
public class FilesTests(Site site, Xunit.Abstractions.ITestOutputHelper output) : IClassFixture<Site>
{
    static Task<AppRig> OpenAsync(Site site, bool phone = false) => AppRig.OpenAsync(site, "", phone ? ColorScheme.Light : ColorScheme.Dark, phone ? 360 : 1280, phone ? 740 : 860, phone);

    static FilePayload Of(string name, byte[] content) => new() { Name = name, MimeType = "application/octet-stream", Buffer = content };
    static FilePayload Of(string name, string text) => Of(name, Encoding.UTF8.GetBytes(text));

    static byte[] Zip(params (string Name, string Text)[] entries)
    {
        using var file = new MemoryStream();
        using (var zip = new ZipArchive(file, ZipArchiveMode.Create, true))
            foreach (var (name, text) in entries)
                using (var entry = zip.CreateEntry(name, name == "mimetype" ? CompressionLevel.NoCompression : CompressionLevel.Optimal).Open()) entry.Write(Encoding.UTF8.GetBytes(text));
        return file.ToArray();
    }

    /// <summary>A real one, printed by the browser.</summary>
    async Task<byte[]> PdfAsync(params string[] pages)
    {
        var page = await site.Browser.NewPageAsync();
        try
        {
            await page.SetContentAsync("<!DOCTYPE html><meta charset=utf-8><style>section{break-after:page}section:last-child{break-after:auto}</style>" + string.Concat(pages.Select(p => $"<section>{p}</section>")));
            return await page.PdfAsync(new() { Format = "A5" });
        }
        finally { await page.CloseAsync(); }
    }

    internal static async Task AskAsync(IPage page, string text)
    {
        var before = await page.Locator(".message.assistant:not(.writing) .prose").CountAsync();
        await page.Locator("#composer").FillAsync(text);
        await page.Locator("#composer").PressAsync("Enter");
        await page.Locator("#agree").Or(page.Locator("#activity")).Or(page.Locator(".message.assistant")).First.WaitForAsync();
        if (await page.Locator("#agree").IsVisibleAsync()) await page.Locator("#agree").ClickAsync();
        await Assertions.Expect(page.Locator(".message.assistant:not(.writing) .under")).ToHaveCountAsync(before + 1, new() { Timeout = 180_000 });
        await Assertions.Expect(page.Locator("#send")).ToBeVisibleAsync(new() { Timeout = 180_000 });
    }

    internal static Task ToyAsync(IPage page) => page.Locator("#model").SelectOptionAsync("tinystories:260k");

    /// <summary>What is kept on the device: the name of each file, and its pages.</summary>
    internal static async Task<Dictionary<string, string[]>> KeptAsync(IPage page)
    {
        var all = await page.EvaluateAsync<string[]>("""
            async () => {
                const texts = [], folder = await (await navigator.storage.getDirectory()).getDirectoryHandle('documents', { create: true });
                for await (const file of folder.values())
                    try { texts.push(await (await file.getFile()).text()); } catch (e) { if (e.name !== 'NotFoundError') throw e; } // deleted since
                return texts;
            }
            """);
        return all.Select(t => JsonDocument.Parse(t).RootElement).ToDictionary(d => d.GetProperty("name").GetString()!, d => d.GetProperty("pages").EnumerateArray().Select(p => p.GetString()!).ToArray());
    }

    static async Task NothingKeptAsync(IPage page)
    {
        for (var i = 0; (await KeptAsync(page)).Count > 0; i++) { Assert.True(i < 50, "The file is still on the device."); await Task.Delay(100); }
    }

    /// <summary>With the real model that compares, 46 MB from Hugging Face. The question and its answer share no word, so words alone never find it.</summary>
    [Fact]
    public async Task A_long_file_is_searched_by_meaning_when_the_user_wants_that()
    {
        const string Answer = "Animals are not allowed.";
        await using var app = await OpenAsync(site);
        var page = app.Page;
        string Page(int i) => i == 20 ? Answer : string.Concat(Enumerable.Repeat($"The rent of flat {i} is paid by the tenant on the first day of the month. ", 9));
        var contract = Of("contract.txt", string.Join('\n', Enumerable.Range(0, 40).Select(Page)));
        var finder = page.Locator("#file-finder");
        async Task<string> ReadAsync(bool prepared = false)
        {
            await page.EvaluateAsync("location.hash = '#/'");
            await page.GetByRole(AriaRole.Link, new() { Name = "New chat" }).First.ClickAsync();
            await ToyAsync(page);
            await page.Locator("#add-files").SetInputFilesAsync(contract);
            await Assertions.Expect(page.Locator("#files")).ToContainTextAsync("contract.txt");
            if (prepared) // a software chip needs longer for it than a question waits
            {
                await page.EvaluateAsync("location.hash = '#/settings'");
                for (var i = 0; await finder.GetAttributeAsync("data-prepared") is null or "0"; i++) { Assert.True(i < 180, "Nothing was compared ahead."); await Task.Delay(1000); await page.EvaluateAsync("location.hash = '#/models'"); await page.EvaluateAsync("location.hash = '#/settings'"); }
                output.WriteLine($"Compared ahead: {await finder.GetAttributeAsync("data-prepared")}");
                await page.EvaluateAsync("location.hash = '#/'");
            }
            await AskAsync(page, "Could she keep her dog?");
            await Assertions.Expect(page.Locator(".from-file")).ToHaveCountAsync(1);
            return await page.Locator(".from-file").TextContentAsync() ?? "";
        }
        Assert.DoesNotContain(Answer, await ReadAsync());
        await page.EvaluateAsync("location.hash = '#/settings'");
        await page.GetByRole(AriaRole.Switch, new() { Name = "Search long files by meaning" }).CheckAsync();
        await page.Locator("#file-finder [data-model='all-minilm'] button").ClickAsync();
        await Assertions.Expect(page.Locator("#file-finder-needs")).ToHaveCountAsync(0, new() { Timeout = 180_000 });
        var read = await ReadAsync(prepared: true);
        await page.EvaluateAsync("location.hash = '#/settings'");
        output.WriteLine($"Compared {await finder.GetAttributeAsync("data-last")}");
        await Assertions.Expect(page.Locator("#file-finder-problem")).ToHaveCountAsync(0);
        Assert.Contains(Answer, read);

        // It is kept on the device beside the file, and goes with it.
        Task<int> KeptMeaningsAsync() => page.EvaluateAsync<int>("async () => { let n = 0; for await (const _ of (await (await navigator.storage.getDirectory()).getDirectoryHandle('meanings', { create: true })).keys()) n++; return n; }");
        for (var i = 0; await KeptMeaningsAsync() != 1; i++) { Assert.True(i < 50, "Nothing was kept."); await Task.Delay(100); }
        await page.EvaluateAsync("location.hash = '#/'");
        await page.Locator("#files button").First.ClickAsync();
        for (var i = 0; await KeptMeaningsAsync() != 0; i++) { Assert.True(i < 50, "It is still there without its file."); await Task.Delay(100); }
        app.AssertClean();
    }

    /// <summary>Who drops a file and presses Enter at once means that file, too: the question waits for it. If it cannot be read, the question stays in the box.</summary>
    [Fact]
    public async Task A_question_that_is_sent_while_a_file_is_read_waits_for_it()
    {
        await using var app = await OpenAsync(site);
        var page = app.Page;
        await ToyAsync(page);
        await AskAsync(page, "Hello"); // the model is here from now on
        // Reading takes as long as the test wants.
        await page.EvaluateAsync("""
            () => {
                const real = Blob.prototype.arrayBuffer;
                let wait;
                (window.hold = () => { wait = new Promise(go => window.goOn = go); })();
                Blob.prototype.arrayBuffer = async function () { await wait; return real.call(this); };
            }
            """);
        await page.Locator("#add-files").SetInputFilesAsync(Of("door.txt", "The code of the door is 4711."));
        await Assertions.Expect(page.Locator("#reading-file")).ToBeVisibleAsync();
        await page.Locator("#composer").FillAsync("What is the code of the door?");
        await page.Locator("#composer").PressAsync("Enter");
        await Task.Delay(500); // time for it to be sent without the file
        await Assertions.Expect(page.Locator(".message.user")).ToHaveCountAsync(1);
        await page.EvaluateAsync("goOn()");
        await Assertions.Expect(page.Locator(".message.user")).ToHaveCountAsync(2, new() { Timeout = 20_000 });
        await Assertions.Expect(page.Locator(".from-file")).ToHaveCountAsync(1);
        await Assertions.Expect(page.Locator("#composer")).ToHaveValueAsync("");
        await Assertions.Expect(page.Locator("#send")).ToBeVisibleAsync(new() { Timeout = 180_000 });

        await page.EvaluateAsync("void hold()");
        await page.Locator("#add-files").SetInputFilesAsync(Of("things.zip", Zip(("a.txt", "a"))));
        await Assertions.Expect(page.Locator("#reading-file")).ToBeVisibleAsync();
        await page.Locator("#composer").FillAsync("What does it say?");
        await page.Locator("#send").ClickAsync();
        await Assertions.Expect(page.Locator("#send-soon")).ToHaveTextAsync("Sending as soon as it's ready");
        await app.ShotAsync("files-send-soon");
        await page.EvaluateAsync("goOn()");
        await Assertions.Expect(page.Locator(".unread")).ToContainTextAsync("things.zip couldn't be added.");
        await Task.Delay(500);
        await Assertions.Expect(page.Locator(".message.user")).ToHaveCountAsync(2);
        await Assertions.Expect(page.Locator("#composer")).ToHaveValueAsync("What does it say?");
        app.AssertClean();
    }

    static ILocator Chips(IPage page) => page.Locator("#files .file:not(#reading-file) .name");

    [Fact]
    public async Task Every_kind_of_file_is_read_in_the_page()
    {
        const string W = "<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body>";
        await using var app = await OpenAsync(site);
        var page = app.Page;
        await page.Locator("#add-files").SetInputFilesAsync(
        [
            Of("notes.md", "# Zoë\r\n\r\nLikes *tea*. お茶が好き"),
            Of("old.txt", [.. "F"u8, 0xFC, .. "r Zo"u8, 0xEB, .. ": 5 "u8, 0x80]), // windows-1252
            Of("wide.csv", [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes("Name;Preis\nTür;90")]),
            Of("letter.docx", Zip(("[Content_Types].xml", "<Types/>"), ("word/document.xml", W + "<w:p><w:r><w:t>Dear Zoë,</w:t></w:r></w:p><w:p><w:r><w:t>the rent is 900.</w:t></w:r></w:p></w:body></w:document>"), ("word/footnotes.xml", W + "<w:p><w:r><w:t>Without heating.</w:t></w:r></w:p></w:body></w:document>"))),
            Of("letter.odt", Zip(("mimetype", "application/vnd.oasis.opendocument.text"), ("content.xml", "<office:document-content><text:p>Written with LibreOffice.</text:p></office:document-content>"))),
            Of("talk.pptx", Zip([.. Enumerable.Range(1, 11).Select(i => ($"ppt/slides/slide{i}.xml", $"<p:sld><a:p><a:r><a:t>Slide {i}</a:t></a:r></a:p></p:sld>")), ("ppt/presentation.xml", "<p/>")])),
            Of("lease.pdf", await PdfAsync("<h1>Lease</h1><p>Tür und Tor für Zoë, 90 €.", "<p>猫は二匹まで飼えます。", "<p>Signed in the harbour of Kiel.")),
            Of("arabic.pdf", Arabic),
            Of("old-japanese.pdf", Japanese), // what its letters are is in a file of its own, which is loaded for it
        ]);
        await Assertions.Expect(page.Locator("#reading-file")).ToHaveCountAsync(0, new() { Timeout = 60_000 });
        Assert.Equal([], await page.Locator(".unread").AllInnerTextsAsync());
        await Assertions.Expect(Chips(page)).ToHaveTextAsync(["notes.md", "old.txt", "wide.csv", "letter.docx", "letter.odt", "talk.pptx", "lease.pdf", "arabic.pdf", "old-japanese.pdf"]);
        await Assertions.Expect(page.Locator("[data-file='talk.pptx'] .note")).ToHaveTextAsync("11 pages");
        await Assertions.Expect(page.Locator("[data-file='lease.pdf'] .note")).ToHaveTextAsync("3 pages");
        await app.ShotAsync("files-many");
        Assert.Empty(await KeptAsync(page)); // nothing was asked yet
        await ToyAsync(page);
        await AskAsync(page, "What is the rent?");
        var kept = await KeptAsync(page);
        Assert.Equal(["# Zoë\r\n\r\nLikes *tea*. お茶が好き"], kept["notes.md"]);
        Assert.Equal(["Für Zoë: 5 €"], kept["old.txt"]);
        Assert.Equal(["Name;Preis\nTür;90"], kept["wide.csv"]);
        Assert.Equal(["Dear Zoë,\nthe rent is 900.\n\nWithout heating."], kept["letter.docx"]);
        Assert.Equal(["Written with LibreOffice."], kept["letter.odt"]);
        Assert.Equal(Enumerable.Range(1, 11).Select(i => $"Slide {i}"), kept["talk.pptx"]);
        Assert.Equal(["Lease\nTür und Tor für Zoë, 90 €.", "猫は二匹まで飼えます。", "Signed in the harbour of Kiel."], kept["lease.pdf"].Select(p => p.Replace("\n\n", "\n")));
        Assert.Equal(["\u0627\u0644\u0639\u0631\u0628\u064A\u0629 find"], kept["arabic.pdf"]); // plain letters, as people ask with them
        Assert.Equal(["猫です"], kept["old-japanese.pdf"]);
        app.AssertClean();
    }

    /// <summary>Its font says of each letter which form it has in the word, as Arabic files do. They are drawn from the left as one sees them, so the last letter comes first.</summary>
    static string Arabic
    {
        get
        {
            var table = "/CIDInit /ProcSet findresource begin 12 dict begin begincmap /CMapName /X def /CMapType 2 def 1 begincodespacerange <00> <FF> endcodespacerange "
                + "9 beginbfchar <01> <FE8D> <02> <FEDF> <03> <FECC> <04> <FEAE> <05> <FE91> <06> <FEF4> <07> <FE94> <08> <FB01> <09> <0020> endbfchar endcmap end end";
            const string Shown = "BT /F1 12 Tf 50 100 Td <07060504030201> Tj ET BT /F1 12 Tf 250 100 Td <08> Tj /F2 12 Tf (nd) Tj ET";
            return $"""
                %PDF-1.4
                1 0 obj <</Type/Catalog/Pages 2 0 R>> endobj
                2 0 obj <</Type/Pages/Kids[3 0 R]/Count 1>> endobj
                3 0 obj <</Type/Page/Parent 2 0 R/MediaBox[0 0 300 200]/Contents 4 0 R/Resources<</Font<</F1 5 0 R/F2 7 0 R>>>>>> endobj
                4 0 obj <</Length {Shown.Length}>> stream
                {Shown}
                endstream endobj
                5 0 obj <</Type/Font/Subtype/Type1/BaseFont/Helvetica/FirstChar 1/LastChar 9/Widths[600 600 600 600 600 600 600 600 300]/ToUnicode 6 0 R>> endobj
                6 0 obj <</Length {table.Length}>> stream
                {table}
                endstream endobj
                7 0 obj <</Type/Font/Subtype/Type1/BaseFont/Helvetica>> endobj
                trailer <</Root 1 0 R/Size 8>>
                %%EOF
                """;
        }
    }

    /// <summary>In Shift-JIS, as older Japanese programs wrote them, without a table of what the letters are.</summary>
    const string Japanese = """
        %PDF-1.4
        1 0 obj <</Type/Catalog/Pages 2 0 R>> endobj
        2 0 obj <</Type/Pages/Kids[3 0 R]/Count 1>> endobj
        3 0 obj <</Type/Page/Parent 2 0 R/MediaBox[0 0 300 200]/Contents 4 0 R/Resources<</Font<</F1 5 0 R>>>>>> endobj
        4 0 obj <</Length 46>> stream
        BT /F1 12 Tf 50 100 Td <944C82C582B7> Tj ET   
        endstream endobj
        5 0 obj <</Type/Font/Subtype/Type0/BaseFont/MS-Gothic/Encoding/90ms-RKSJ-H/DescendantFonts[6 0 R]>> endobj
        6 0 obj <</Type/Font/Subtype/CIDFontType2/BaseFont/MS-Gothic/CIDSystemInfo<</Registry(Adobe)/Ordering(Japan1)/Supplement 2>>/DW 1000/FontDescriptor 7 0 R>> endobj
        7 0 obj <</Type/FontDescriptor/FontName/MS-Gothic/Flags 4/FontBBox[0 -136 1000 859]/ItalicAngle 0/Ascent 859/Descent -140/CapHeight 700/StemV 80>> endobj
        trailer <</Root 1 0 R/Size 8>>
        %%EOF
        """;

    [Fact]
    public async Task Each_question_brings_what_fits_from_a_long_file()
    {
        await using var app = await OpenAsync(site);
        var page = app.Page;
        await ToyAsync(page);
        string Filler(int p) => string.Concat(Enumerable.Range(0, 12).Select(i => $"<p>Paragraph {i} of page {p} says a few things about bread and butter."));
        await page.Locator("#add-files").SetInputFilesAsync(Of("The \"long\" lease.pdf", await PdfAsync([.. Enumerable.Range(1, 30).Select(p => Filler(p) + (p == 17 ? "<p>The tenant may keep two zebras in the garden." : p == 23 ? "<p>A harpsichord is played only before noon." : ""))])));
        await Assertions.Expect(Chips(page)).ToHaveTextAsync(["The \"long\" lease.pdf"], new() { Timeout = 60_000 });
        await Assertions.Expect(page.Locator("#composer")).ToHaveAttributeAsync("placeholder", "Ask something about it");
        await AskAsync(page, "How many zebras are allowed?");
        var read = page.Locator(".message.user .from-file");
        await Assertions.Expect(read).ToHaveCountAsync(1);
        Assert.Matches("^Read .*part.* of The \"long\" lease.pdf, .*17", await read.Locator("summary").InnerTextAsync());
        await read.Locator("summary").ClickAsync();
        await Assertions.Expect(read.Locator(".prose")).ToContainTextAsync("The tenant may keep two zebras in the garden.");
        await app.ShotAsync("files-read");

        // After a reload the file is read from the device. The next question brings something else, and the first keeps what it had.
        await app.ReloadAsync();
        await page.Locator(".chats .item a").First.ClickAsync();
        await Assertions.Expect(Chips(page)).ToHaveTextAsync(["The \"long\" lease.pdf"]);
        await AskAsync(page, "And when is the harpsichord played?");
        await Assertions.Expect(read).ToHaveCountAsync(2);
        Assert.Contains("two zebras", await read.First.Locator(".prose").TextContentAsync());
        Assert.Contains("before noon", await read.Last.Locator(".prose").TextContentAsync());
        Assert.DoesNotContain("two zebras", await read.Last.Locator(".prose").TextContentAsync()); // that it knows already

        // The chat as a file names what was read.
        var download = await page.RunAndWaitForDownloadAsync(() => page.GetByRole(AriaRole.Button, new() { NameRegex = new("^Save the chat") }).ClickAsync());
        Assert.Matches(@"\*Read .* of The ""long"" lease\.pdf, .*17", await File.ReadAllTextAsync(await download.PathAsync()));

        // Taken out, later questions do without it.
        await page.GetByRole(AriaRole.Button, new() { Name = "Remove The \"long\" lease.pdf" }).ClickAsync();
        await Assertions.Expect(page.Locator("#files")).ToHaveCountAsync(0);
        await NothingKeptAsync(page);
        await AskAsync(page, "And the bread?");
        await Assertions.Expect(read).ToHaveCountAsync(2);
        app.AssertClean();
    }

    /// <summary>The user forgot the file, adds it, and asks again. When the chat goes, its files go, too.</summary>
    [Fact]
    public async Task A_file_added_later_counts_for_the_same_question_and_goes_with_the_chat()
    {
        await using var app = await OpenAsync(site, phone: true);
        var page = app.Page;
        await ToyAsync(page);
        await AskAsync(page, "What is the code of the door?");
        await Assertions.Expect(page.Locator(".from-file")).ToHaveCountAsync(0);
        await page.Locator("#add-files").SetInputFilesAsync(Of("A house with a very long name that does not fit on any phone at all, and more.txt", "The code of the door is 4711."));
        await Assertions.Expect(Chips(page)).ToHaveCountAsync(1);
        await page.Locator("#again").ClickAsync();
        await Assertions.Expect(page.Locator(".versions")).ToContainTextAsync("2 / 2", new() { Timeout = 180_000 });
        await Assertions.Expect(page.Locator(".from-file summary")).ToContainTextAsync("Read all of A house with");
        await page.Locator(".from-file summary").ClickAsync();
        await Assertions.Expect(page.Locator(".from-file .prose")).ToContainTextAsync("4711");
        await app.ShotAsync("files-phone");
        Assert.Single(await KeptAsync(page));
        await page.EvaluateAsync("document.querySelector('[aria-label^=\"Delete the chat\"]').click()");
        await Assertions.Expect(page.Locator("#files")).ToHaveCountAsync(0);
        await Assertions.Expect(page.Locator(".welcome")).ToBeVisibleAsync();
        await NothingKeptAsync(page);
        app.AssertClean();
    }

    /// <summary>As Excel writes it: the words in a list of their own, dates and money as bare numbers with a format.</summary>
    static byte[] Workbook(int customers)
    {
        const string Links = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        var words = new List<string> { "Rent of the shop", "Customers of the year", "Name", "Since", "Boxes", "Paid" };
        var rows = new StringBuilder("<row r=\"1\"><c r=\"A1\" t=\"s\"><v>1</v></c></row><row r=\"3\"><c r=\"A3\" t=\"s\"><v>2</v></c><c r=\"B3\" t=\"s\"><v>3</v></c><c r=\"C3\" t=\"s\"><v>4</v></c><c r=\"D3\" t=\"s\"><v>5</v></c></row>");
        for (var i = 1; i <= customers; i++)
        {
            rows.Append($"<row r=\"{i + 3}\"><c r=\"A{i + 3}\" t=\"s\"><v>{words.Count}</v></c><c r=\"B{i + 3}\" s=\"1\"><v>{46000 + i}</v></c><c r=\"C{i + 3}\"><v>{i * 7}</v></c><c r=\"D{i + 3}\" s=\"2\"><f>C{i + 3}*12.5</f><v>{i * 87.5}</v></c></row>");
            words.Add(i == 150 ? "Zebra & Sons" : $"Customer {i}");
        }
        return Zip(("[Content_Types].xml", "<Types/>"),
            ("xl/workbook.xml", $"<workbook xmlns:r=\"{Links}\"><sheets><sheet name=\"Costs\" sheetId=\"1\" r:id=\"rId1\"/><sheet name=\"Old prices\" sheetId=\"2\" state=\"hidden\" r:id=\"rId2\"/><sheet name=\"Customers\" sheetId=\"3\" r:id=\"rId3\"/></sheets></workbook>"),
            ("xl/_rels/workbook.xml.rels", "<Relationships>" + string.Concat(new[] { "worksheets/sheet1", "worksheets/sheet2", "worksheets/sheet3", "styles", "sharedStrings" }.Select((part, i) => $"<Relationship Id=\"rId{i + 1}\" Type=\"{Links}/{(i < 3 ? "worksheet" : part)}\" Target=\"{part}.xml\"/>")) + "</Relationships>"),
            ("xl/styles.xml", "<styleSheet><numFmts><numFmt numFmtId=\"164\" formatCode=\"#,##0.00\\ &quot;€&quot;\"/></numFmts><cellXfs><xf numFmtId=\"0\"/><xf numFmtId=\"14\"/><xf numFmtId=\"164\"/></cellXfs></styleSheet>"),
            ("xl/sharedStrings.xml", "<sst>" + string.Concat(words.Select(w => $"<si><t>{System.Net.WebUtility.HtmlEncode(w)}</t></si>")) + "</sst>"),
            ("xl/worksheets/sheet1.xml", "<worksheet><sheetData><row r=\"1\"><c r=\"A1\" t=\"s\"><v>0</v></c><c r=\"B1\" s=\"2\"><v>900</v></c></row></sheetData></worksheet>"),
            ("xl/worksheets/sheet2.xml", "<worksheet><sheetData><row r=\"1\"><c r=\"A1\"><v>1</v></c></row></sheetData></worksheet>"),
            ("xl/worksheets/sheet3.xml", $"<worksheet><sheetData>{rows}</sheetData></worksheet>"));
    }

    [Fact]
    public async Task The_page_goes_on_while_a_long_table_is_read()
    {
        await using var app = await OpenAsync(site);
        var page = app.Page;
        await ToyAsync(page);
        await page.EvaluateAsync("() => { window.still = 0; let last = performance.now(); setInterval(() => { const now = performance.now(); window.still = Math.max(window.still, now - last); last = now; }, 5); }");
        var rows = int.TryParse(Environment.GetEnvironmentVariable("BRAINSPAWN_ROWS"), out var many) ? many : 5_000; // 60,000 are the most that is kept
        var file = Path.Combine(Path.GetTempPath(), $"brainspawn-{Guid.NewGuid():N}.xlsx"); // the way through the browser's own port is slow for large ones
        await File.WriteAllBytesAsync(file, Workbook(rows));
        try
        {
            await page.EvaluateAsync("() => { window.still = 0; }");
            var watch = System.Diagnostics.Stopwatch.StartNew();
            await page.Locator("#add-files").SetInputFilesAsync(file);
            await Assertions.Expect(page.Locator("#files .file:not(#reading-file) .note")).ToHaveTextAsync(rows < 60_000 ? "2 sheets" : "the first part", new() { Timeout = 180_000 });
            var (took, still) = (watch.ElapsedMilliseconds, await page.EvaluateAsync<double>("() => window.still"));
            Console.WriteLine($"{rows} rows: read in {took} ms, the page stood still for {still:0} ms at most");
            Assert.True(still < took / 4.0, $"The page stood still for {still:0} of {took} ms.");
        }
        finally { File.Delete(file); }
        app.AssertClean();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_question_about_a_table_brings_its_rows_and_the_titles_of_the_columns(bool phone)
    {
        await using var app = await OpenAsync(site, phone);
        var page = app.Page;
        await ToyAsync(page);
        await page.Locator("#add-files").SetInputFilesAsync(
        [
            Of("shop.xlsx", Workbook(300)),
            Of("list.ods", Zip(("mimetype", "application/vnd.oasis.opendocument.spreadsheet"), ("content.xml", "<office:document-content><office:body><office:spreadsheet><table:table table:name=\"Tasks\"><table:table-row><table:table-cell><text:p>Paint</text:p></table:table-cell>"
                + "<table:table-cell office:value-type=\"date\" office:date-value=\"2026-12-25\"><text:p>25.12.26</text:p></table:table-cell></table:table-row></table:table></office:spreadsheet></office:body></office:document-content>"))),
        ]);
        await Assertions.Expect(Chips(page)).ToHaveTextAsync(["shop.xlsx", "list.ods"], new() { Timeout = 60_000 });
        await Assertions.Expect(page.Locator("[data-file='shop.xlsx'] .note")).ToHaveTextAsync("2 sheets"); // and nothing of the hidden one
        await Assertions.Expect(page.Locator("[data-file='list.ods'] .note")).ToHaveCountAsync(0);
        await AskAsync(page, "How many boxes did Zebra take?");
        var read = page.Locator(".message.user .from-file").Filter(new() { HasText = "shop.xlsx" });
        await Assertions.Expect(read.Locator("summary")).ToHaveTextAsync(new System.Text.RegularExpressions.Regex("^Read (a part|\\d+ parts) of shop.xlsx, sheet Customers$"));
        await read.Locator("summary").ClickAsync();
        foreach (var words in new[] { "Name | Since | Boxes | Paid", "Zebra & Sons | 2026-05-08 | 1050 | 13125.00 €" }) await Assertions.Expect(read.Locator(".prose")).ToContainTextAsync(words);
        await read.ScrollIntoViewIfNeededAsync();
        await app.ShotAsync("files-table" + (phone ? "-phone" : ""));
        var kept = await KeptAsync(page);
        Assert.Equal("Rent of the shop | 900.00 €", kept["shop.xlsx"][0]);
        Assert.Equal(302, kept["shop.xlsx"][1].Split('\n').Length);
        Assert.Equal(["Paint | 2026-12-25"], kept["list.ods"]);

        // From the device again, after a reload.
        await app.ReloadAsync();
        await page.Locator(".chats .item a").First.DispatchEventAsync("click"); // on a phone the list is out of sight
        await Assertions.Expect(page.Locator("[data-file='shop.xlsx'] .note")).ToHaveTextAsync("2 sheets");
        await AskAsync(page, "And Customer 77?");
        await Assertions.Expect(page.Locator(".message.user .from-file").Filter(new() { HasText = "shop.xlsx" }).Last.Locator("summary")).ToContainTextAsync("sheet Customers");
        app.AssertClean();
    }

    [Fact]
    public async Task What_cannot_be_read_is_said()
    {
        await using var app = await OpenAsync(site);
        var page = app.Page;
        var locked = "%PDF-1.4\n1 0 obj<</Type/Catalog/Pages 2 0 R>>endobj\n2 0 obj<</Type/Pages/Kids[3 0 R]/Count 1>>endobj\n3 0 obj<</Type/Page/Parent 2 0 R/MediaBox[0 0 9 9]>>endobj\n"
            + $"4 0 obj<</Filter/Standard/V 1/R 2/P -4/O<{new string('a', 64)}>/U<{new string('b', 64)}>>>endobj\ntrailer<</Root 1 0 R/Encrypt 4 0 R/ID[<00><00>]/Size 5>>\n%%EOF";
        (FilePayload File, string Says)[] files =
        [
            (Of("nothing.xlsx", Zip(("xl/workbook.xml", "<workbook/>"))), "It is empty."),
            (Of("table.xlsb", Zip(("xl/workbook.bin", "?"))), "Save it as XLSX"),
            (Of("things.zip", Zip(("a.txt", "a"))), "This is a ZIP file."),
            (Of("photo.jpg", [0xFF, 0xD8, 0xFF, 0xE0, 0, 16, 74, 70, 73, 70, 0]), "This file type isn't supported."),
            (Of("empty.txt", ""), "It is empty."),
            (Of("half.docx", Zip(("word/document.xml", "<w:t>Text</w:t>"))[..60]), "The file is damaged or has a password."),
            (Of("old.doc", [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1]), "Save it as DOCX, XLSX or PDF"),
            (Of("scan.pdf", await PdfAsync("<div style='width:200px;height:200px;background:teal'></div>")), "Scanned pages are pictures"),
            (Of("locked.pdf", locked), "It has a password."),
            (Of("broken.pdf", "%PDF-1.7\nnothing of the kind"), "It's damaged or isn't a real PDF file."),
        ];
        await page.Locator("#add-files").SetInputFilesAsync([.. files.Select(f => f.File), Of("good.txt", "This one is good.")]);
        await Assertions.Expect(Chips(page)).ToHaveTextAsync(["good.txt"], new() { Timeout = 60_000 });
        await app.ShotAsync("files-unread");
        var said = await page.Locator(".unread").AllInnerTextsAsync();
        Assert.Equal(files.Length, said.Count);
        foreach (var ((file, says), text) in files.Zip(said))
        {
            Assert.StartsWith(file.Name + " couldn't be added.", text);
            Assert.Contains(says, text);
        }
        await page.Locator(".unread button").First.ClickAsync();
        await Assertions.Expect(page.Locator(".unread")).ToHaveCountAsync(files.Length - 1);
    }

    [Fact]
    public async Task A_file_can_be_dropped_on_the_page()
    {
        await using var app = await OpenAsync(site);
        var page = app.Page;
        const string Drag = """
            (type) => {
                const data = new DataTransfer();
                data.items.add(new File(['Dropped, and read.'], 'dropped.txt', { type: 'text/plain' }));
                return !document.querySelector('#transcript').dispatchEvent(new DragEvent(type, { dataTransfer: data, bubbles: true, cancelable: true }));
            }
            """;
        Assert.True(await page.EvaluateAsync<bool>(Drag, "dragover")); // otherwise the browser would open the file in the place of the app
        await Assertions.Expect(page.Locator("#drop-here")).ToBeVisibleAsync();
        await app.ShotAsync("files-drop");
        await page.EvaluateAsync(Drag, "dragleave");
        await Assertions.Expect(page.Locator("#drop-here")).ToHaveCountAsync(0);
        await page.EvaluateAsync(Drag, "dragover");
        Assert.True(await page.EvaluateAsync<bool>(Drag, "drop"));
        await Assertions.Expect(Chips(page)).ToHaveTextAsync(["dropped.txt"]);
        await Assertions.Expect(page.Locator("#drop-here")).ToHaveCountAsync(0);
        Assert.False(await page.EvaluateAsync<bool>("document.querySelector('#transcript').dispatchEvent(new DragEvent('dragover', { dataTransfer: new DataTransfer(), bubbles: true, cancelable: true })) === false")); // text that is dragged is left alone
        app.AssertClean();
    }
}
