using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Microsoft.Playwright;

namespace BrainSpawn.Web.Tests;

/// <summary>Files in a chat: they are read in the page, and each question brings what fits from them.</summary>
public class FilesTests(Site site) : IClassFixture<Site>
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

    static async Task AskAsync(IPage page, string text)
    {
        var before = await page.Locator(".message.assistant:not(.writing) .prose").CountAsync();
        await page.Locator("#composer").FillAsync(text);
        await page.Locator("#composer").PressAsync("Enter");
        await page.Locator("#agree").Or(page.Locator("#activity")).Or(page.Locator(".message.assistant")).First.WaitForAsync();
        if (await page.Locator("#agree").IsVisibleAsync()) await page.Locator("#agree").ClickAsync();
        await Assertions.Expect(page.Locator(".message.assistant:not(.writing) .under")).ToHaveCountAsync(before + 1, new() { Timeout = 90_000 });
        await Assertions.Expect(page.Locator("#send")).ToBeVisibleAsync(new() { Timeout = 90_000 });
    }

    static Task ToyAsync(IPage page) => page.Locator("#model").SelectOptionAsync("tinystories:260k");

    /// <summary>What is kept on the device: the name of each file, and its pages.</summary>
    static async Task<Dictionary<string, string[]>> KeptAsync(IPage page)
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
        await page.GetByRole(AriaRole.Button, new() { Name = "Take out The \"long\" lease.pdf" }).ClickAsync();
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
        await Assertions.Expect(page.Locator(".versions")).ToContainTextAsync("2 / 2", new() { Timeout = 90_000 });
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

    [Fact]
    public async Task What_cannot_be_read_is_said()
    {
        await using var app = await OpenAsync(site);
        var page = app.Page;
        var locked = "%PDF-1.4\n1 0 obj<</Type/Catalog/Pages 2 0 R>>endobj\n2 0 obj<</Type/Pages/Kids[3 0 R]/Count 1>>endobj\n3 0 obj<</Type/Page/Parent 2 0 R/MediaBox[0 0 9 9]>>endobj\n"
            + $"4 0 obj<</Filter/Standard/V 1/R 2/P -4/O<{new string('a', 64)}>/U<{new string('b', 64)}>>>endobj\ntrailer<</Root 1 0 R/Encrypt 4 0 R/ID[<00><00>]/Size 5>>\n%%EOF";
        (FilePayload File, string Says)[] files =
        [
            (Of("table.xlsx", Zip(("xl/workbook.xml", "<workbook/>"))), "Save the table as CSV"),
            (Of("things.zip", Zip(("a.txt", "a"))), "This is a ZIP file."),
            (Of("photo.jpg", [0xFF, 0xD8, 0xFF, 0xE0, 0, 16, 74, 70, 73, 70, 0]), "This is none of them."),
            (Of("empty.txt", ""), "It is empty."),
            (Of("half.docx", Zip(("word/document.xml", "<w:t>Text</w:t>"))[..60]), "The file is damaged, or it has a password."),
            (Of("old.doc", [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1]), "Save it as DOCX or PDF"),
            (Of("scan.pdf", await PdfAsync("<div style='width:200px;height:200px;background:teal'></div>")), "A scanned page is a picture"),
            (Of("locked.pdf", locked), "It has a password."),
            (Of("broken.pdf", "%PDF-1.7\nnothing of the kind"), "It is damaged, or no real PDF file."),
        ];
        await page.Locator("#add-files").SetInputFilesAsync([.. files.Select(f => f.File), Of("good.txt", "This one is good.")]);
        await Assertions.Expect(Chips(page)).ToHaveTextAsync(["good.txt"], new() { Timeout = 60_000 });
        await app.ShotAsync("files-unread");
        var said = await page.Locator(".unread").AllInnerTextsAsync();
        Assert.Equal(files.Length, said.Count);
        foreach (var ((file, says), text) in files.Zip(said))
        {
            Assert.StartsWith(file.Name + " could not be added.", text);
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
