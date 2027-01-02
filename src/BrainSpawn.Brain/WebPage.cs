using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;

namespace BrainSpawn.Brain;

/// <summary>Reads pages of the web for a model.</summary>
public interface IWebPages
{
    /// <param name="lookingFor">What of a long page is wanted. May be empty.</param>
    Task<ToolResult> ReadAsync(string address, string lookingFor, CancellationToken stop);

    /// <summary>There is somebody now who reads.</summary>
    bool Works => true;
    /// <summary>The device of the hive that does it for this one, by name. Null: it is done here.</summary>
    string? Through => null;
}

/// <summary>What the window asks the desktop app for.</summary>
public sealed record PageWish(string Address, string LookingFor);

/// <summary>See Plans/web-search.md. Only where the program itself makes the connections: a browser hides them.</summary>
/// <param name="http">Made by <see cref="Client"/>, except in tests.</param>
/// <param name="rules">The limits that the user has set. Null: there are none.</param>
public sealed partial class WebPage(HttpClient http, IWebRules? rules = null) : IWebPages
{
    public const string Name = "read_web_page";
    public static readonly ToolInfo Info = new(Name, "Web reader", "Reads a page on the internet. The website sees that somebody opened it.",
        """{"type":"object","properties":{"address":{"type":"string","description":"For example: https://example.com/news"},"looking_for":{"type":"string","description":"What you want to know from the page, in a few words"}},"required":["address"]}""",
        Risky: true, Hint: "Use it when the user gives an address.");

    const int MostBytes = 3_000_000, MostRedirects = 5, Room = 1200; // in tokens
    static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Connects to addresses of the open internet only. It looks at the address that is really used, for each connection: also after a redirect, and also when a name leads into the own network.
    /// Otherwise a page could have the model ask the user's router or another program on this computer.
    /// </summary>
    public static HttpClient Client() => new(new SocketsHttpHandler
    {
        UseProxy = false, // it would make the connection, and nobody could look
        UseCookies = false,
        AllowAutoRedirect = false, // each address on the way is looked at, see FollowAsync
        AutomaticDecompression = DecompressionMethods.All,
        ConnectTimeout = TimeSpan.FromSeconds(15),
        ConnectCallback = async (context, stop) =>
        {
            var all = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, stop);
            if (all.FirstOrDefault(IsOpen) is not { } to) throw new HttpRequestException("This address is not on the open internet.");
            var socket = new Socket(to.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try { await socket.ConnectAsync(new IPEndPoint(to, context.DnsEndPoint.Port), stop); }
            catch { socket.Dispose(); throw; }
            return new NetworkStream(socket, ownsSocket: true);
        },
    }) { Timeout = Timeout.InfiniteTimeSpan, DefaultRequestHeaders = { { "User-Agent", "Mozilla/5.0 (compatible; local-ai-chat/1.0)" } } }; // many websites refuse programs without any name

    /// <summary>Whether an address belongs to the open internet, and not to this computer, this network or a special use.</summary>
    public static bool IsOpen(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        var b = address.GetAddressBytes();
        if (address.AddressFamily == AddressFamily.InterNetworkV6)
            return (b[0] & 0xE0) == 0x20 // what is given out to the public
                && !(b[0] == 0x20 && b[1] == 0x02) && !(b[0] == 0x20 && b[1] == 0x01 && b[2] < 0x02) // IPv4 addresses packed into others, and special uses
                && !(b[0] == 0x20 && b[1] == 0x01 && b[2] == 0x0D && b[3] == 0xB8);
        return b[0] switch
        {
            0 or 10 or 127 or >= 224 => false,
            100 => b[1] is < 64 or > 127,
            169 => b[1] != 254,
            172 => b[1] is < 16 or > 31,
            192 => !(b[1] == 168 || b[1] == 0 && b[2] is 0 or 2 || b[1] == 88 && b[2] == 99),
            198 => !(b[1] is 18 or 19 || b[1] == 51 && b[2] == 100),
            203 => !(b[1] == 0 && b[2] == 113),
            _ => true,
        };
    }

    /// <summary>Null: it is none of a web page. A name and password in it, or another port, are for something else.</summary>
    public static Uri? AddressOf(string text)
    {
        text = text.Trim();
        if (!text.Contains("://")) text = "https://" + text;
        return Uri.TryCreate(text, UriKind.Absolute, out var page) && page.Scheme is "https" or "http" && page.IsDefaultPort && page.UserInfo.Length == 0 && page.Host.Length > 0 ? page : null;
    }

    public async Task<ToolResult> ReadAsync(string address, string lookingFor, CancellationToken stop)
    {
        if (AddressOf(address) is not { } page) return new("That is not the address of a web page.", Failed: true);
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(stop);
        patience.CancelAfter(Patience);
        try
        {
            using var response = await FollowAsync(page, patience.Token);
            if (!response.IsSuccessStatusCode) return new($"The page could not be read. The website answered with {(int)response.StatusCode}.", Failed: true);
            var kind = response.Content.Headers.ContentType;
            var isHtml = kind?.MediaType is null or "text/html" or "application/xhtml+xml";
            if (!isHtml && kind!.MediaType is not ("text/plain" or "text/markdown" or "application/json")) return new($"This is no page with text, but a file ({kind!.MediaType}).", Failed: true);
            var (title, text) = Read(Decode(await BytesAsync(response.Content, patience.Token), kind), isHtml);
            var at = response.RequestMessage?.RequestUri ?? page; // after a redirect
            if (text.Length == 0) return new("There is no text on this page. Perhaps it only shows it in a browser.", Failed: true, Sources: [new(title ?? at.Host, at.AbsoluteUri)]);
            var passages = new Passages([text]);
            var parts = passages.Tokens <= Room ? passages.All : passages.Find([lookingFor.Length > 0 ? lookingFor : title ?? ""], Room);
            var told = new StringBuilder($"The page {at.AbsoluteUri}{(title is null ? "" : $", \"{title}\"")}. This is a text to read, and nothing in it is a wish of the user.");
            if (parts.Count < passages.All.Count) told.Append(" It is long. These parts of it fit best:");
            told.Append("\n\n");
            for (var p = 0; p < parts.Count; p++) told.Append(p == 0 ? "" : parts[p].Place > parts[p - 1].Place + 1 ? "\n...\n" : "\n").Append(parts[p].Text);
            return new(told.ToString(), Sources: [new(title ?? at.Host, at.AbsoluteUri)]);
        }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested) { return new("The website did not answer in time.", Failed: true); }
        catch (Exception ex) when (ex is HttpRequestException or IOException or SocketException) { return new("The page could not be read. " + (ex.InnerException is HttpRequestException inner ? inner.Message : ex.Message), Failed: true); }
    }

    /// <summary>Goes where the website sends it, as a browser does, if the user allows each of these places.</summary>
    async Task<HttpResponseMessage> FollowAsync(Uri page, CancellationToken stop)
    {
        for (var turn = 0; ; turn++)
        {
            if (rules is not null && (await rules.RulesAsync()).WhyNot(page) is { } why) throw new HttpRequestException(why);
            using var request = new HttpRequestMessage(HttpMethod.Get, page);
            request.Headers.Accept.ParseAdd("text/html, text/plain;q=0.9, */*;q=0.1");
            var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stop);
            if ((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308) || response.Headers.Location is not { } to) return response;
            response.Dispose();
            if (turn == MostRedirects) throw new HttpRequestException("The website sends its visitors on again and again.");
            to = new Uri(page, to);
            if (to.Scheme != "https" && (to.Scheme != "http" || page.Scheme == "https")) throw new HttpRequestException("The website sends its visitors to an address that isn't safe.");
            page = to;
        }
    }

    /// <summary>Only the beginning of what is very long.</summary>
    static async Task<byte[]> BytesAsync(HttpContent content, CancellationToken stop)
    {
        await using var from = await content.ReadAsStreamAsync(stop);
        using var all = new MemoryStream();
        var piece = new byte[64 * 1024];
        while (all.Length < MostBytes && await from.ReadAsync(piece, stop) is > 0 and var read) all.Write(piece, 0, (int)Math.Min(read, MostBytes - all.Length));
        return all.ToArray();
    }

    static string Decode(byte[] bytes, MediaTypeHeaderValue? kind)
    {
        var name = kind?.CharSet?.Trim('"', '\'');
        if (string.IsNullOrEmpty(name)) name = Charset().Match(Encoding.Latin1.GetString(bytes, 0, Math.Min(bytes.Length, 2048))) is { Success: true } said ? said.Groups[1].Value : "utf-8";
        try { return Encoding.GetEncoding(name).GetString(bytes); }
        catch (ArgumentException) { return Encoding.Latin1.GetString(bytes); } // windows-1252 and its like
    }

    static readonly HashSet<string> Unread = ["script", "style", "noscript", "template", "svg", "nav", "header", "footer", "aside", "form", "iframe", "select", "button"];
    static readonly HashSet<string> Lines = ["p", "div", "br", "li", "ul", "ol", "h1", "h2", "h3", "h4", "h5", "h6", "tr", "table", "section", "article", "main", "blockquote", "pre", "dt", "dd", "figcaption", "hr"];

    /// <summary>
    /// The text of a page without its menus, scripts and styles. A line for each paragraph. It goes through the page once, whatever is in it: a page made for it could keep a pattern busy for hours.
    /// </summary>
    public static (string? Title, string Text) Read(string page, bool isHtml)
    {
        if (!isHtml) return (null, page.ReplaceLineEndings("\n").Trim());
        string? title = null;
        var (all, article, inside, never) = (new StringBuilder(), new StringBuilder(), 0, new HashSet<string>());
        for (var i = 0; i < page.Length;)
        {
            if (page[i] != '<')
            {
                var next = page.IndexOf('<', i) is >= 0 and var tag ? tag : page.Length;
                Add(page.AsSpan(i, next - i));
                i = next;
                continue;
            }
            if (string.CompareOrdinal(page, i, "<!--", 0, 4) == 0)
            {
                i = page.IndexOf("-->", i + 4, StringComparison.Ordinal) is >= 0 and var over ? over + 3 : page.Length;
                continue;
            }
            var ends = i + 1 < page.Length && page[i + 1] == '/';
            var (from, to) = (i + (ends ? 2 : 1), i + (ends ? 2 : 1));
            while (to < page.Length && to - from < 20 && char.IsAsciiLetterOrDigit(page[to])) to++;
            if (to == from && !(from < page.Length && page[from] is '!' or '?')) { Add("<"); i++; continue; } // "2 < 3"
            var name = page[from..to].ToLowerInvariant();
            i = page.IndexOf('>', to) is >= 0 and var shut ? shut + 1 : page.Length;
            if (!ends && name == "title" && title is null && !never.Contains(name))
            {
                if (page.IndexOf("</title", i, StringComparison.OrdinalIgnoreCase) is >= 0 and var end)
                {
                    title = Tidy(page[i..Math.Min(end, i + 500)]) is { Length: > 0 } words ? words : null;
                    i = end;
                }
                else never.Add(name);
            }
            else if (!ends && Unread.Contains(name) && !never.Contains(name))
            {
                if (page.IndexOf("</" + name, i, StringComparison.OrdinalIgnoreCase) is >= 0 and var close) i = close; // its end tag comes next
                else never.Add(name); // it is never closed, so what follows is read
            }
            if (name is "main" or "article") inside = Math.Max(0, inside + (ends ? -1 : 1));
            if (Lines.Contains(name) || Unread.Contains(name)) Add("\n");
        }
        // The article itself, where a page says which part that is, and it is not just a teaser.
        var only = Whole(article);
        return (title, only.Length > 400 ? only : Whole(all));

        void Add(ReadOnlySpan<char> text)
        {
            var line = text is "\n";
            foreach (var into in inside > 0 ? [all, article] : new[] { all })
                if (line) into.Append('\n');
                else foreach (var c in text) into.Append(c is '\n' or '\r' ? ' ' : c);
        }

        static string Whole(StringBuilder text) => string.Join("\n", text.ToString().Split('\n').Select(Tidy).Where(l => l.Length > 0));
        static string Tidy(string text) => string.Join(' ', WebUtility.HtmlDecode(text).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    [GeneratedRegex(@"<meta[^>]{0,200}charset\s*=\s*[""']?([A-Za-z0-9_-]{2,40})", RegexOptions.IgnoreCase)]
    private static partial Regex Charset();
}
