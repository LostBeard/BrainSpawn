using System.Text.Json;

namespace BrainSpawn.Brain;

/// <summary>Which websites the web reader may open.</summary>
public enum WebReach { All, Only, Except }

/// <summary>The user's limits for <see cref="WebPage"/>, for all assistants and for the other devices that read pages through this one.</summary>
/// <param name="Sites">Names like "example.com". What lies below them belongs to them: "news.example.com".</param>
public sealed record WebRules(WebReach Reach = WebReach.All, List<string>? Sites = null)
{
    public const int MostSites = 1000;

    /// <summary>Why a page is not opened, for the user and the model. Null: it may be.</summary>
    public string? WhyNot(Uri page)
    {
        if (Reach == WebReach.All) return null;
        var host = page.IdnHost.TrimEnd('.').ToLowerInvariant();
        var listed = Sites?.Exists(s => host == s || host.EndsWith("." + s, StringComparison.Ordinal)) == true;
        return listed == (Reach == WebReach.Only) ? null : $"The user's settings don't allow opening {host}. Only the user can change that, in BrainSpawn under Tools.";
    }

    /// <summary>What was typed, as it is kept.</summary>
    /// <param name="lines">Names or whole addresses, one in each line.</param>
    /// <exception cref="ArgumentException">With a sentence for the user.</exception>
    public static WebRules Of(WebReach reach, string lines)
    {
        var sites = new List<string>();
        foreach (var line in lines.Split(['\n', ',', ' ', '\t', '\r'], StringSplitOptions.RemoveEmptyEntries))
        {
            var site = SiteOf(line) ?? throw new ArgumentException($"\"{(line.Length > 60 ? line[..60] + "..." : line)}\" isn't the name of a website. Write it like this: example.com");
            if (!sites.Contains(site)) sites.Add(site);
        }
        if (sites.Count > MostSites) throw new ArgumentException($"That's too many websites. You can list up to {MostSites}.");
        if (reach != WebReach.All && sites.Count == 0) throw new ArgumentException("Add at least one website.");
        return new(reach, sites.Count > 0 ? sites : null);
    }

    /// <exception cref="ArgumentException">It comes from a file or a page, and is not in order.</exception>
    public static WebRules Checked(WebRules? read) => read is not null && Enum.IsDefined(read.Reach) ? Of(read.Reach, string.Join('\n', read.Sites ?? [])) : throw new ArgumentException("These are no rules for websites.");

    static string? SiteOf(string typed)
    {
        typed = typed.Contains("://") ? typed : "https://" + (typed.StartsWith("*.", StringComparison.Ordinal) ? typed[2..] : typed);
        if (!Uri.TryCreate(typed, UriKind.Absolute, out var page) || page.Scheme is not ("https" or "http")) return null;
        var host = page.IdnHost.TrimEnd('.').ToLowerInvariant();
        if (host.StartsWith("www.", StringComparison.Ordinal) && host.Count(c => c == '.') > 1) host = host[4..]; // whoever writes it means the website
        return Uri.CheckHostName(host) == UriHostNameType.Dns && host.Contains('.') || Uri.CheckHostName(host) == UriHostNameType.IPv4 ? host : null;
    }
}

public interface IWebRules
{
    /// <exception cref="Exception">They are not known. Then nothing may be opened.</exception>
    Task<WebRules> RulesAsync();

    /// <exception cref="ArgumentException">With a sentence for the user.</exception>
    Task SaveAsync(WebRules rules);
}

/// <summary>As a file. One that cannot be read counts as a limit, not as none.</summary>
public sealed class WebRulesFile(string file) : IWebRules
{
    public async Task<WebRules> RulesAsync()
    {
        if (!File.Exists(file)) return new();
        try
        {
            await using var stream = File.OpenRead(file);
            return WebRules.Checked(await JsonSerializer.DeserializeAsync(stream, BrainJson.Default.WebRules));
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or UnauthorizedAccessException) { throw new IOException("BrainSpawn can't read your list of websites, so no page is opened. Save it again under Tools.", ex); }
    }

    public Task SaveAsync(WebRules rules) => WebRules.Checked(rules) is { Reach: WebReach.All, Sites: null } ? WholeFile.DeleteAsync(file) : WholeFile.WriteAsync(file, JsonSerializer.SerializeToUtf8Bytes(WebRules.Checked(rules), BrainJson.Default.WebRules));
}
