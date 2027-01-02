using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using SpawnDev.AI;

namespace BrainSpawn.Brain;

/// <summary>Asks the providers themselves: from BrainSpawn's own server, and in a browser without the desktop app from the page.</summary>
/// <param name="http">It must not follow to another address: what is asked and the key are for this one.</param>
public sealed class Providers(IProviderStore store, HttpClient http) : IProviders
{
    static readonly TimeSpan Patience = TimeSpan.FromSeconds(30); // for a list

    public async Task<List<Provider>> ProvidersAsync() => [.. (await store.ListAsync()).Select(p => p.WithoutKey())];

    async Task<Provider?> FindAsync(string id) => (await store.ListAsync()).Find(p => p.Id == id);

    public async Task SaveAsync(Provider provider) =>
        await store.SaveAsync(Provider.Checked(provider.WithKeyOf(await FindAsync(provider.Id))) ?? throw new ArgumentException("A provider needs a name and an address."));

    public Task RemoveAsync(string id) => store.DeleteAsync(id);

    public async Task<List<ProviderModel>> ModelsAsync(Provider provider, CancellationToken stop = default)
    {
        var address = Provider.AddressOf(provider.Address) ?? throw new IOException("That isn't an address. It looks like this: https://api.example.com/v1");
        if (Provider.WhyNot(address) is { } why) throw new IOException(why);
        provider = (provider with { Address = address }).WithKeyOf(await FindAsync(provider.Id));
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(stop);
        patience.CancelAfter(Patience);
        try
        {
            using var response = await SendAsync(provider, HttpMethod.Get, provider.ListAt, null, patience.Token);
            var body = await response.Content.ReadAsStringAsync(patience.Token);
            if (!response.IsSuccessStatusCode) throw new IOException(OpenAiWords.Refusal((int)response.StatusCode, body));
            return Provider.ModelsIn(body) is { Count: > 0 } models ? models : throw new IOException($"{provider.Host} answers, but names no models.");
        }
        catch (JsonException) { throw new IOException($"{provider.Host} answers, but not the way a provider of models does. Check the address."); }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested) { throw new IOException($"{provider.Host} doesn't answer."); }
    }

    public async Task<HttpResponseMessage> SendAsync(string id, string question, CancellationToken stop) =>
        await FindAsync(id) switch
        {
            null => throw new IOException("This provider has been removed."),
            { Off: true } provider => throw new IOException($"{provider.Name} is switched off. You can switch it on under Online models on the Models page."),
            var provider => await SendAsync(provider, HttpMethod.Post, provider.AskAt, question, stop),
        };

    async Task<HttpResponseMessage> SendAsync(Provider provider, HttpMethod method, string address, string? body, CancellationToken stop)
    {
        using var request = new HttpRequestMessage(method, address);
        if (provider.Anthropic)
        {
            request.Headers.Add("anthropic-version", AnthropicWords.Version);
            if (provider.Key is { } own) request.Headers.TryAddWithoutValidation("x-api-key", own);
            if (OperatingSystem.IsBrowser()) request.Headers.Add("anthropic-dangerous-direct-browser-access", "true"); // what they ask of a page: the key in it is the user's own, and nobody else gets to see it
        }
        else if (provider.Key is { } key) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        // In a browser: not to another address, and without telling where the question comes from.
        if (OperatingSystem.IsBrowser()) request.Options.Set(new HttpRequestOptionsKey<IDictionary<string, object>>("WebAssemblyFetchOptions"), new Dictionary<string, object> { ["redirect"] = "error", ["credentials"] = "omit", ["referrerPolicy"] = "no-referrer" });
        if (body is not null) request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        try { return await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stop); }
        catch (HttpRequestException ex)
        {
            throw new IOException(OperatingSystem.IsBrowser() ? $"Your browser couldn't reach {provider.Host}. Some providers don't allow questions from websites. The desktop app can ask them." : $"{provider.Host} can't be reached.", ex);
        }
    }

    /// <summary>Asks a model and passes the answer on as it comes. Returns why it ended: "stop", or "length" at the limit.</summary>
    /// <param name="onThought">Gets what it thinks, if the provider tells that. Some models think without being asked to.</param>
    /// <param name="think">It is asked to think first.</param>
    public static async Task<string> AskAsync(IProviders providers, string id, string model, IReadOnlyList<AiChatMessage> messages, AiGenerationOptions options, IReadOnlyList<string>? tools, Action<string>? onThought, Action<string> onText, Action<AiChatUsage> onUsage, Action<AiToolCall>? onCall, CancellationToken stop, bool think = false)
    {
        var anthropic = (await providers.ProvidersAsync()).Find(p => p.Id == id)?.Anthropic == true;
        for (var bare = false; ;)
        {
            IAnswerReader answer = anthropic ? new AnthropicWords.Answer(onThought, onText, onUsage, onCall) : new OpenAiWords.Answer(onThought, onText, onUsage, onCall);
            var question = anthropic ? AnthropicWords.Question(model, messages, options, tools, bare, think) : OpenAiWords.Question(model, messages, options, tools, bare, think);
            using var response = await providers.SendAsync(id, question, stop);
            if (!response.IsSuccessStatusCode)
            {
                var why = OpenAiWords.Refusal((int)response.StatusCode, await response.Content.ReadAsStringAsync(stop));
                if (!bare && (int)response.StatusCode is 400 or 422 && ((string[])["max_tokens", "temperature", "top_p"]).Any(w => why.Contains(w, StringComparison.OrdinalIgnoreCase))) { bare = true; continue; } // some of OpenAI's models take less
                if (think && (int)response.StatusCode is 400 or 422 && (why.Contains("reasoning", StringComparison.OrdinalIgnoreCase) || why.Contains("thinking", StringComparison.OrdinalIgnoreCase))) { think = false; continue; } // this one cannot
                if (tools is { Count: > 0 } && (int)response.StatusCode is 400 or 404 or 422 && why.Contains("tool", StringComparison.OrdinalIgnoreCase))
                {
                    Console.WriteLine($"[providers] {model} is asked without tools: {why}");
                    tools = null;
                    continue;
                }
                throw new IOException(why);
            }
            using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(stop));
            while (await reader.ReadLineAsync(stop) is { } line) if (answer.Read(line)) break;
            answer.End();
            return answer.Reason ?? throw new HttpRequestException("The answer was cut off.");
        }
    }
}

/// <summary>Providers in a folder, a JSON file each.</summary>
public sealed class ProviderFiles(string folder, Action<string> log) : IProviderStore
{
    readonly JsonFiles<Provider> _files = new(folder, BrainJson.Default.Provider, p => p.Id, Provider.Checked, log);

    public async Task<List<Provider>> ListAsync() => [.. (await _files.ListAsync()).OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)];
    public Task SaveAsync(Provider provider) => _files.SaveAsync(provider);
    public Task DeleteAsync(string id) => ToolServer.IsId(id) ? _files.DeleteAsync(id) : Task.CompletedTask;
}
