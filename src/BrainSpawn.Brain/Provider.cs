using System.Net;
using System.Net.Sockets;
using System.Text.Json;

namespace BrainSpawn.Brain;

/// <summary>A model that somebody else runs.</summary>
/// <param name="Name">What the provider calls it.</param>
/// <param name="Title">What people call it, when the provider says that.</param>
/// <param name="Chat">How many tokens it reads at once. 0: the provider does not say.</param>
/// <param name="Sees">It takes pictures. Null: the provider does not say.</param>
/// <param name="Tools">It can use tools. Null: likewise.</param>
/// <param name="Thinks">It can think first. Null: likewise.</param>
public sealed record ProviderModel(string Name, string? Title = null, int Chat = 0, bool? Sees = null, bool? Tools = null, bool? Thinks = null);

/// <summary>Somebody who runs models and is asked over the network in OpenAI's or Anthropic's words: a company, or a program on this computer or at home (Plans/outside-providers.md).</summary>
/// <param name="Id">It stays when the user calls the provider something else.</param>
/// <param name="Address">Up to where "/chat/completions" would follow. One that ends with "/messages" is asked in Anthropic's words (<see cref="Anthropic"/>).</param>
/// <param name="Key">A page is never told it.</param>
/// <param name="HasKey">There is one. What a page sends back with this and without a <paramref name="Key"/> leaves the key as it is.</param>
/// <param name="Models">Those the user has chosen. Only these are on any list.</param>
/// <param name="Off">It came out of a backup, which can be from anybody: nothing is sent to it, and its models are on no list, until the user has looked at it and saved it.</param>
public sealed record Provider(string Id, string Name, string Address, string? Key = null, bool HasKey = false, IReadOnlyList<ProviderModel>? Models = null, bool Off = false)
{
    /// <summary>What another version or a curious user may have stored or typed, brought back to what the app takes. Null when it leads nowhere.</summary>
    public static Provider? Checked(Provider? read)
    {
        if (read is null || !ToolServer.IsId(read.Id) || string.IsNullOrWhiteSpace(read.Name) || AddressOf(read.Address) is not { } address || WhyNot(address) is not null) return null;
        var (name, key) = (read.Name.Trim(), read.Key?.Trim());
        return read with
        {
            Name = name.Length > ToolServer.LongestName ? name[..ToolServer.LongestName] : name, Address = address, Key = key is { Length: > 0 } && !key.Any(char.IsControl) ? key : null,
            Models = [.. (read.Models ?? []).Where(m => !string.IsNullOrWhiteSpace(m?.Name)).DistinctBy(m => m.Name)],
        };
    }

    const string Messages = "/messages", AnthropicsHost = "api.anthropic.com";

    /// <summary>It is asked in the words of Anthropic's API, and not in OpenAI's.</summary>
    public bool Anthropic => Address.EndsWith(Messages, StringComparison.Ordinal);

    /// <summary>Where questions go.</summary>
    public string AskAt => Anthropic ? Address : Address + "/chat/completions";

    /// <summary>Where the list of its models is. Anthropic gives 20 at once if not asked for more.</summary>
    public string ListAt => Anthropic ? Address[..^Messages.Length] + "/models?limit=1000" : Address + "/models";

    /// <summary>People paste what they find: with or without /v1, with /chat/completions, without https. Null: it is no address.</summary>
    public static string? AddressOf(string? typed)
    {
        var text = typed?.Trim() ?? "";
        if (text.Length == 0) return null;
        if (!text.Contains("://")) text = (Uri.TryCreate("http://" + text, UriKind.Absolute, out var bare) && IsNear(bare) ? "http://" : "https://") + text;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp || uri.UserInfo.Length > 0) return null;
        var path = uri.AbsolutePath.TrimEnd('/');
        foreach (var end in (string[])["/chat/completions", "/models"]) if (path.EndsWith(end, StringComparison.OrdinalIgnoreCase)) path = path[..^end.Length];
        if (path.Length == 0) path = "/v1";
        if (path.EndsWith(Messages, StringComparison.OrdinalIgnoreCase)) path = path[..^Messages.Length] + Messages;
        else if (uri.Host.Equals(AnthropicsHost, StringComparison.OrdinalIgnoreCase)) path += Messages;
        return uri.GetLeftPart(UriPartial.Authority) + path;
    }

    /// <summary>Why nothing may be sent to this address, in words. Null: it may.</summary>
    public static string? WhyNot(string address) => Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttp && !IsNear(uri)
        ? "This address isn't encrypted, so others could read your messages and your key on the way. Use an address that begins with https." : null;

    /// <summary>On this computer or in the network at home, where encryption is rare.</summary>
    static bool IsNear(Uri uri)
    {
        if (uri.IsLoopback) return true;
        if (!IPAddress.TryParse(uri.Host.Trim('[', ']'), out var ip)) return !uri.Host.Contains('.') || uri.Host.EndsWith(".local", StringComparison.OrdinalIgnoreCase) || uri.Host.EndsWith(".home.arpa", StringComparison.OrdinalIgnoreCase);
        if (ip.AddressFamily == AddressFamily.InterNetworkV6) return ip.IsIPv6LinkLocal || ip.IsIPv6UniqueLocal;
        return ip.GetAddressBytes() is [10, ..] or [192, 168, ..] or [169, 254, ..] or [172, >= 16 and <= 31, ..];
    }

    /// <summary>What is sent there leaves this computer.</summary>
    public bool Outside => !(Uri.TryCreate(Address, UriKind.Absolute, out var uri) && uri.IsLoopback);

    /// <summary>It is sent as anybody on the way could read it.</summary>
    public bool Open => Outside && Address.StartsWith("http://", StringComparison.OrdinalIgnoreCase);

    /// <summary>Where it goes, as the user knows it: "api.example.com".</summary>
    public string Host => Uri.TryCreate(Address, UriKind.Absolute, out var uri) ? uri.Authority : Address;

    /// <summary>As a page may see it, and a file that may leave this device.</summary>
    public Provider WithoutKey() => this with { Key = null, HasKey = Key is not null };

    /// <summary>With the key it had, when the user has not typed another. Never for another host: that one would be told a key that is not for it.</summary>
    public Provider WithKeyOf(Provider? before) => Key is { Length: > 0 } ? this with { HasKey = true }
        : HasKey && before?.Key is { } key && Same(before.Address, Address) ? this with { Key = key } : this with { Key = null, HasKey = false };

    static bool Same(string one, string other) => Uri.TryCreate(one, UriKind.Absolute, out var a) && Uri.TryCreate(other, UriKind.Absolute, out var b)
        && string.Equals(a.GetLeftPart(UriPartial.Authority), b.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase);

    /// <summary>What a provider says it has. Every one says a little more than OpenAI's list, and each in its own way: OpenRouter, vLLM, llama.cpp, LM Studio.</summary>
    public static List<ProviderModel> ModelsIn(string json)
    {
        using var read = JsonDocument.Parse(json);
        var root = read.RootElement;
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("data", out var data)) root = data;
        var found = new List<ProviderModel>();
        if (root.ValueKind != JsonValueKind.Array) return found;
        foreach (var m in root.EnumerateArray())
        {
            if (m.ValueKind != JsonValueKind.Object || Text(m, "id") is not { } name) continue;
            var chat = Number(m, "context_length") ?? Number(m, "max_model_len") ?? Number(m, "max_context_length") ?? Number(m, "max_input_tokens") ?? (m.TryGetProperty("meta", out var meta) && meta.ValueKind == JsonValueKind.Object ? Number(meta, "n_ctx") ?? Number(meta, "n_ctx_train") : null) ?? 0;
            var takes = m.TryGetProperty("architecture", out var kind) && kind.ValueKind == JsonValueKind.Object ? Words(kind, "input_modalities") : null;
            var gives = kind.ValueKind == JsonValueKind.Object ? Words(kind, "output_modalities") : null;
            if (gives is not null && !gives.Contains("text")) continue; // it draws or speaks
            var knows = Words(m, "supported_parameters");
            var can = m.TryGetProperty("capabilities", out var told) && told.ValueKind == JsonValueKind.Object ? told : default; // Anthropic's list
            bool? thinks = Can(can, "thinking") is null ? null : can.GetProperty("thinking") is var ways && ways.TryGetProperty("types", out var types) && Can(types, "adaptive") == true;
            found.Add(new(name, (Text(m, "name") ?? Text(m, "display_name")) is { } title && title != name ? title : null, chat, takes?.Contains("image") ?? Can(can, "image_input"), knows?.Contains("tools"), knows?.Contains("reasoning") ?? thinks));
        }
        return [.. found.DistinctBy(m => m.Name).OrderBy(m => m.Title ?? m.Name, StringComparer.OrdinalIgnoreCase)];
    }

    static bool? Can(JsonElement of, string what) => of.ValueKind == JsonValueKind.Object && of.TryGetProperty(what, out var one) && one.ValueKind == JsonValueKind.Object
        && one.TryGetProperty("supported", out var yes) && yes.ValueKind is JsonValueKind.True or JsonValueKind.False ? yes.GetBoolean() : null;

    static string? Text(JsonElement json, string name) => json.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text ? text : null;
    static int? Number(JsonElement json, string name) => json.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number) && number > 0 ? (int)Math.Min(number, int.MaxValue) : null;
    static List<string>? Words(JsonElement json, string name) => json.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array ? [.. value.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString()!)] : null;
}

/// <summary>Where the providers of this device are kept, keys and all.</summary>
public interface IProviderStore
{
    Task<List<Provider>> ListAsync();
    Task SaveAsync(Provider provider);
    Task DeleteAsync(string id);
}

/// <summary>What a page needs of them, wherever it asks from. The keys it gives are never told again.</summary>
public interface IProviders
{
    /// <summary>All of them, without asking any.</summary>
    Task<List<Provider>> ProvidersAsync();

    /// <summary>Which models it has. The provider may be new, and not saved yet. Throws an <see cref="IOException"/> with a sentence for the user.</summary>
    Task<List<ProviderModel>> ModelsAsync(Provider provider, CancellationToken stop = default);

    /// <summary>Adds it, or replaces the one with its id. Throws an <see cref="ArgumentException"/> when it is none.</summary>
    Task SaveAsync(Provider provider);
    Task RemoveAsync(string id);

    /// <summary>Passes a question on, as <see cref="OpenAiWords.Question"/> or <see cref="AnthropicWords.Question"/> writes it, and comes back when the answer begins.</summary>
    Task<HttpResponseMessage> SendAsync(string id, string question, CancellationToken stop);
}
