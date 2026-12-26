using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using BrainSpawn.Brain;
using SpawnDev.SpawnJS;
using SpawnDev.SpawnJS.JSObjects;
using File = SpawnDev.SpawnJS.JSObjects.File;

namespace BrainSpawn.Web.Chat;

/// <summary>
/// The text of a file that the user adds to a chat, read in the page. The file itself stays with the browser: a PDF goes to pdf.js (wwwroot/pdfjs), which is loaded with the first one, and of an office
/// file only the part with its text is unpacked.
/// </summary>
public static class FileText
{
    const int Head = 4096;

    /// <param name="progress">Which page is being read, and of how many.</param>
    /// <exception cref="IOException">It has no text that can be read here. The message says why, for the user.</exception>
    public static async Task<TextFile> ReadAsync(SpawnJSRuntime js, File file, Action<int, int> progress)
    {
        List<string> pages;
        List<string>? sheets = null;
        bool cut;
        try
        {
            var head = await BytesAsync(file, 0, Head);
            if (head.AsSpan().StartsWith("PK\u0003\u0004"u8)) (pages, cut, sheets) = await OfficeAsync(file, new(js));
            else (pages, cut) = head.AsSpan(0, Math.Min(head.Length, 1024)).IndexOf("%PDF-"u8) >= 0 ? await PdfAsync(js, file, progress)
                : head.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xD0, 0xCF, 0x11, 0xE0]) ? throw new IOException("It has a password, or an old office program made it. Save it as DOCX, XLSX or PDF without a password, and add that.")
                : await PlainAsync(file, head);
        }
        catch (JSException ex) { throw new IOException("The browser could not read it: " + ex.Message, ex); }
        if (pages.TrueForAll(string.IsNullOrWhiteSpace)) throw new IOException(pages.Count > 0 && file.Size > 0 ? "There is no text in it. A scanned page is a picture, which BrainSpawn cannot read yet." : "It is empty.");
        return new(Guid.NewGuid().ToString("N"), file.Name, pages, cut, sheets);
    }

    static async Task<byte[]> BytesAsync(Blob file, long from, long to)
    {
        using var part = file.Slice(from, Math.Min(to, file.Size));
        using var buffer = await part.ArrayBuffer();
        using var bytes = new Uint8Array(buffer);
        return bytes.ReadBytes();
    }

    static async Task<(List<string>, bool)> PlainAsync(File file, byte[] head)
    {
        const long Most = TextFile.Longest * 3L; // bytes, in most languages
        var wide = head is [0xFF, 0xFE, ..] ? "utf-16le" : head is [0xFE, 0xFF, ..] ? "utf-16be" : null;
        if (wide is null && head.Contains((byte)0)) throw new IOException("BrainSpawn reads PDF, Word, Excel, PowerPoint and OpenDocument files, and all kinds of plain text. This is none of them.");
        using var part = file.Slice(0, Math.Min(file.Size, Most));
        var text = wide is null ? await part.TextAsString() ?? "" : await AsAsync(wide);
        if (wide is null && text.AsSpan(0, Math.Min(text.Length, 200_000)).Contains('\uFFFD')) text = await AsAsync("windows-1252"); // from an older program
        var cut = file.Size > Most || text.Length > TextFile.Longest;
        return ([text.Length > TextFile.Longest ? text[..TextFile.Longest] : text], cut);

        async Task<string> AsAsync(string kind)
        {
            using var buffer = await part.ArrayBuffer();
            using var decoder = new TextDecoder(kind, null!);
            return decoder.Decode(buffer);
        }
    }

    // ------------------------------------------------------------------ office files

    static async Task<(List<string> Pages, bool Cut, List<string>? Sheets)> OfficeAsync(File file, Pauses pauses)
    {
        var entries = await EntriesAsync(file);
        var tables = new SheetText();
        if (SheetText.IsExcel(entries.Keys))
        {
            foreach (var (part, into, most) in tables.Excel(entries.Keys)) await UnpackAsync(file, entries[part], into, most, pauses);
            return (tables.Pages, tables.Cut, tables.Names);
        }
        if (entries.ContainsKey("xl/workbook.bin")) throw new IOException("BrainSpawn cannot read this kind of Excel file. Save it as XLSX, and add that.");
        var parts = OfficeText.PartsOf(entries.Keys);
        if (parts.Count == 0) throw new IOException("This is a ZIP file. Unpack it, and add the files that matter.");
        if (parts is ["content.xml"] && await IsOpenTableAsync(file, entries, pauses))
        {
            await UnpackAsync(file, entries["content.xml"], tables.OpenDocument(), TextFile.Longest, pauses);
            tables.End();
            return (tables.Pages, tables.Cut, tables.Names);
        }
        var (pages, letters) = (new List<string>(), 0);
        foreach (var name in parts)
        {
            var text = new OfficeText();
            await UnpackAsync(file, entries[name], text, TextFile.Longest - letters, pauses);
            if (name.StartsWith("word/", StringComparison.Ordinal) && pages.Count > 0) pages[^1] += "\n\n" + string.Join('\n', text.End()); // footnotes are no page of their own
            else pages.AddRange(text.End());
            if (text.Stopped) return (pages, true, null);
            letters += text.Length;
        }
        return (pages, false, null);
    }

    /// <summary>An OpenDocument file says in the part "mimetype" what it is.</summary>
    static async Task<bool> IsOpenTableAsync(File file, Dictionary<string, Entry> entries, Pauses pauses)
    {
        var kind = new KindXml();
        await UnpackAsync(file, entries["mimetype"], kind, 200, pauses);
        return kind.Said.Contains("opendocument.spreadsheet", StringComparison.Ordinal);
    }

    sealed class KindXml : OfficeXml
    {
        public string Said { get; private set; } = "";
        public override int Length => Said.Length;
        protected override bool Takes => true;
        protected override void Text(string text) => Said += text;
        protected override void Mark(ReadOnlySpan<char> name, ReadOnlySpan<char> mark, bool closes, bool empty) { }
    }

    sealed record Entry(int Method, long Packed, long Size, long At);

    /// <summary>What is in a ZIP file: that stands at its end.</summary>
    static async Task<Dictionary<string, Entry>> EntriesAsync(File file)
    {
        var size = (long)file.Size;
        var tail = await BytesAsync(file, Math.Max(0, size - 65_557), size);
        var end = tail.AsSpan().LastIndexOf("PK\u0005\u0006"u8);
        if (end < 0 || end + 22 > tail.Length) throw Damaged();
        var (length, from) = (BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(end + 12)), BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(end + 16)));
        if (length > 16 << 20 || from + (long)length > size) throw Damaged();
        var list = await BytesAsync(file, from, from + (long)length);
        var entries = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase); // as office programs take the names
        for (var at = 0; at + 46 <= list.Length && list.AsSpan(at).StartsWith("PK\u0001\u0002"u8);)
        {
            int Short(int offset) => BinaryPrimitives.ReadUInt16LittleEndian(list.AsSpan(at + offset));
            long Long(int offset) => BinaryPrimitives.ReadUInt32LittleEndian(list.AsSpan(at + offset));
            var name = Short(28);
            if (at + 46 + name > list.Length) throw Damaged();
            entries[Encoding.UTF8.GetString(list, at + 46, name).Replace('\\', '/')] = new(Short(10), Long(20), Long(24), Long(42));
            at += 46 + name + Short(30) + Short(32);
        }
        return entries;
    }

    /// <summary>Piece by piece: the XML is many times as large as the text in it.</summary>
    /// <param name="most">In characters. When there is more, it says so in <see cref="OfficeXml.Stopped"/>.</param>
    static async Task UnpackAsync(File file, Entry entry, OfficeXml text, int most, Pauses pauses)
    {
        var head = await BytesAsync(file, entry.At, entry.At + 30);
        if (head.Length < 30 || !head.AsSpan().StartsWith("PK\u0003\u0004"u8)) throw Damaged();
        var from = entry.At + 30 + BinaryPrimitives.ReadUInt16LittleEndian(head.AsSpan(26)) + BinaryPrimitives.ReadUInt16LittleEndian(head.AsSpan(28));
        using var packed = file.Slice(from, from + entry.Packed);
        if (entry.Method is not (0 or 8)) throw Damaged();
        using var stream = packed.Stream();
        using var unpack = entry.Method == 8 ? new DecompressionStream("deflate-raw") : null;
        using var plain = unpack is null ? null : stream.PipeThrough(unpack);
        using var decode = new TextDecoderStream();
        using var letters = (plain ?? stream).PipeThrough(decode);
        using var reader = letters.GetReader();
        while (true)
        {
            using var read = await reader.Read();
            if (read.Done) return;
            text.Add(read.JSRef!.Get<string?>("value") ?? "");
            await pauses.TakeAsync(); // pieces that are there already come without one
            if (text.Length <= most) continue;
            await reader.Cancel();
            text.Stopped = true;
            return;
        }
    }

    static IOException Damaged() => new("The file is damaged, or it has a password.");

    // ------------------------------------------------------------------ PDF

    static Task<SpawnJSObjectReference>? _pdfjs;

    static async Task<SpawnJSObjectReference> LibraryAsync(SpawnJSRuntime js, string home)
    {
        var library = await js.Import<SpawnJSObjectReference>(home + "pdf.min.mjs");
        library.Set("GlobalWorkerOptions.workerSrc", home + "pdf.worker.min.mjs");
        return library;
    }

    static async Task<(List<string>, bool)> PdfAsync(SpawnJSRuntime js, File file, Action<int, int> progress)
    {
        var home = new Uri(new Uri(js.Get<string>("document.baseURI")), "pdfjs/").ToString();
        SpawnJSObjectReference library;
        try { library = await (_pdfjs ??= LibraryAsync(js, home)); }
        catch (Exception ex)
        {
            _pdfjs = null; // the next one tries again
            throw new IOException("What reads PDF files could not be loaded. Is there a connection to where BrainSpawn comes from? " + ex.Message, ex);
        }
        using var buffer = await file.ArrayBuffer();
        using var data = new Uint8Array(buffer);
        using var loading = library.Call<object, SpawnJSObjectReference>("getDocument", new { data, cMapUrl = home + "cmaps/", cMapPacked = true, disableFontFace = true, useSystemFonts = false, isEvalSupported = false, verbosity = 0 });
        try
        {
            SpawnJSObjectReference pdf;
            try { pdf = await loading.GetAsync<SpawnJSObjectReference>("promise"); }
            catch (JSException ex) { throw new IOException(ex.Message.Contains("password", StringComparison.OrdinalIgnoreCase) ? "It has a password. Save it without one, and add that." : "It is damaged, or no real PDF file. " + ex.Message, ex); }
            using (pdf)
            {
                var (pages, letters, count) = (new List<string>(), 0, pdf.Get<int>("numPages"));
                for (var i = 1; i <= count; i++)
                {
                    progress(i, count);
                    using var page = await pdf.CallAsync<int, SpawnJSObjectReference>("getPage", i);
                    using var content = await page.CallAsync<SpawnJSObjectReference>("getTextContent");
                    using var items = content.Get<SpawnJSObjectReference>("items");
                    var text = PdfText.Page(JsonSerializer.Deserialize(js.Call<SpawnJSObjectReference, string[], string>("JSON.stringify", items, ["str", "hasEOL"]), ChatJson.Default.ListPdfPiece) ?? [], letters => js.Call<string, string, string>("String.prototype.normalize.call", letters, "NFKC"));
                    page.CallVoid("cleanup");
                    if (letters + text.Length > TextFile.Longest) return (pages, true);
                    letters += text.Length;
                    pages.Add(text);
                }
                return (pages, false);
            }
        }
        finally { await loading.CallVoidAsync("destroy"); } // ends its worker's part, too
    }
}
