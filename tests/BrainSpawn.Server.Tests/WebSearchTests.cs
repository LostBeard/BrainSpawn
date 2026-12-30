using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BrainSpawn.Brain;

namespace BrainSpawn.Server.Tests;

/// <summary>Searching the web with a service of the user's choice, against answers in the form that each one documents. Nothing here reaches a real one.</summary>
public class WebSearchTests
{
    sealed class Service(Func<HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<(HttpMethod Method, string Address, string Headers, string Body)> Asked { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken stop)
        {
            await Task.Delay(1, stop);
            var body = request.Content is { } content ? await content.ReadAsStringAsync(stop) : "";
            lock (Asked) Asked.Add((request.Method, request.RequestUri!.AbsoluteUri, request.Headers.ToString(), body));
            return answer();
        }
    }

    sealed class Store(SearchSettings now) : ISearchStore
    {
        public SearchSettings Now { get; private set; } = now;
        public Task<SearchSettings> ReadAsync() => Task.FromResult(Now);
        public Task WriteAsync(SearchSettings settings) { Now = settings; return Task.CompletedTask; }
    }

    static readonly SearchSettings Brave = new(SearchService.Brave, "secret-1"), Tavily = new(SearchService.Tavily, "secret-1"), Own = new(SearchService.SearXNG, Address: "http://192.168.1.5:8080/searx");
    static HttpResponseMessage Json(object what, HttpStatusCode code = HttpStatusCode.OK) => new(code) { Content = new StringContent(JsonSerializer.Serialize(what)) };
    static SearchSettings Of(string service) => service switch { "Brave" => Brave, "Tavily" => Tavily, _ => Own };

    [Theory]
    [InlineData("Brave")]
    [InlineData("Tavily")]
    [InlineData("SearXNG")]
    public async Task What_is_found_is_told_with_its_sources(string name)
    {
        object Hit(string title, string url, string text) => name == "Brave" ? new { title, url, description = text } : new { title, url, content = text };
        object[] hits = [Hit("Ferry <strong>times</strong>", "https://ferries.example.com/", "Leaves at 7:45 &amp; 9:10"), Hit("Again", "https://ferries.example.com/", "the same page"), Hit("Trap", "javascript:alert(1)", "no page of the web"),
            Hit("Long", "https://long.example.com/", new string('x', 5000)), .. Enumerable.Range(0, 20).Select(i => Hit($"More {i}", $"https://more.example.com/{i}", "more"))];
        var service = new Service(() => Json(name == "Brave" ? new { web = new { results = hits } } : new { results = hits }));
        var result = await new WebSearch(new(service), new Store(Of(name))).SearchAsync(" ferry &\n times ", default);
        Assert.False(result.Failed, result.Text);
        Assert.Contains("1. Ferry times\nhttps://ferries.example.com/\nLeaves at 7:45 & 9:10", result.Text);
        Assert.Equal(6, result.Sources!.Count);
        Assert.Equal(["Ferry times", "Long", "More 0"], result.Sources.Take(3).Select(s => s.Title));
        Assert.InRange(result.Text.Length, 100, 2000);
        Assert.DoesNotContain("secret-1", result.Text);

        var (method, address, headers, body) = Assert.Single(service.Asked);
        Assert.DoesNotContain("secret-1", address + body); // addresses end up in the logs of others
        switch (name)
        {
            case "Brave":
                Assert.Equal((HttpMethod.Get, "https://api.search.brave.com/res/v1/web/search?q=ferry%20%26%20%20times&count=6"), (method, address));
                Assert.Contains("X-Subscription-Token: secret-1", headers);
                break;
            case "Tavily":
                Assert.Equal((HttpMethod.Post, "https://api.tavily.com/search"), (method, address));
                Assert.Contains("Authorization: Bearer secret-1", headers);
                Assert.Equal("ferry &  times", JsonDocument.Parse(body).RootElement.GetProperty("query").GetString());
                break;
            default:
                Assert.Equal((HttpMethod.Get, "http://192.168.1.5:8080/searx/search?q=ferry%20%26%20%20times&format=json"), (method, address));
                break;
        }
    }

    [Theory]
    [InlineData("Brave", 422, "did not accept the key")] // what it really answers to a wrong one
    [InlineData("Tavily", 401, "did not accept the key")]
    [InlineData("Tavily", 432, "used up")]
    [InlineData("Brave", 429, "too many questions")]
    [InlineData("SearXNG", 403, "add json to search.formats")]
    [InlineData("SearXNG", 301, "at another address")]
    [InlineData("SearXNG", 500, "(500)")]
    public async Task What_went_wrong_is_said_in_words(string name, int code, string words)
    {
        var result = await new WebSearch(new(new Service(() => Json(new { }, (HttpStatusCode)code))), new Store(Of(name))).SearchAsync("x", default);
        Assert.True(result.Failed);
        Assert.Contains(words, result.Text);
        Assert.DoesNotContain("secret-1", result.Text);
    }

    [Theory]
    [InlineData("<html>", true)]
    [InlineData("[]", true)]
    [InlineData("""{"web":null,"results":7}""", false)]
    [InlineData("""{"web":{"results":[7,null,{"url":5}]},"results":[7,null,{"url":5}]}""", false)]
    public async Task An_answer_of_another_form_breaks_nothing(string answer, bool failed)
    {
        foreach (var one in new[] { Brave, Tavily, Own })
        {
            var result = await new WebSearch(new(new Service(() => new(HttpStatusCode.OK) { Content = new StringContent(answer) })), new Store(one)).SearchAsync("x", default);
            Assert.Equal((failed, null), (result.Failed, result.Sources));
        }
    }

    [Fact]
    public async Task Stop_is_the_users_and_nothing_is_asked_without_a_service_or_words()
    {
        using var stop = new CancellationTokenSource();
        await stop.CancelAsync();
        var service = new Service(() => Json(new { }));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new WebSearch(new(service), new Store(Brave)).SearchAsync("x", stop.Token));
        Assert.True((await new WebSearch(new(service), new Store(new())).SearchAsync("x", default)).Failed);
        Assert.True((await new WebSearch(new(service), new Store(Brave)).SearchAsync(" \n", default)).Failed);
        Assert.Empty(service.Asked);
    }

    [Fact]
    public async Task The_key_is_kept_never_told_and_never_given_to_another_service()
    {
        var folder = Directory.CreateTempSubdirectory("brainspawn-search-").FullName;
        try
        {
            var file = Path.Combine(folder, "search.json");
            var store = new SearchFile(file, _ => { });
            var search = new WebSearch(new(new Service(() => Json(new { }))), store);
            Assert.Equal(new SearchSettings(), await search.SettingsAsync());
            await search.SaveAsync(new(SearchService.Tavily, " secret-1 "));
            Assert.Equal(new(SearchService.Tavily, ""), await search.SettingsAsync());
            await search.SaveAsync(new(SearchService.Tavily, "")); // left empty: as it was
            Assert.Equal("secret-1", (await store.ReadAsync()).Key);
            Assert.Contains("Enter your key for Brave", (await Assert.ThrowsAsync<ArgumentException>(() => search.SaveAsync(new(SearchService.Brave, "")))).Message);
            foreach (var bad in new[] { "two words", "line\nbreak", "schlüssel" }) await Assert.ThrowsAsync<ArgumentException>(() => search.SaveAsync(new(SearchService.Brave, bad))); // none of these can be sent
            foreach (var bad in new[] { "", "search.example.com", "file:///c:/x", "https://me:pass@example.com" }) await Assert.ThrowsAsync<ArgumentException>(() => search.SaveAsync(new(SearchService.SearXNG, Address: bad)));
            Assert.Equal("secret-1", (await store.ReadAsync()).Key); // what was refused changed nothing

            await search.SaveAsync(new(SearchService.SearXNG, "secret-2", "https://search.example.com/?q=x"));
            Assert.Equal(new(SearchService.SearXNG, null, "https://search.example.com"), await store.ReadAsync());
            Assert.DoesNotContain("secret", await File.ReadAllTextAsync(file));
            await search.SaveAsync(new());
            Assert.False(File.Exists(file));
            await File.WriteAllTextAsync(file, "{ damaged");
            Assert.Equal(new SearchSettings(), await store.ReadAsync());
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public async Task The_window_can_choose_the_service_and_other_pages_cannot()
    {
        await using var rig = await ServerRig.StartAsync("cpu");
        using var window = await rig.WindowAsync();
        async Task<HttpResponseMessage> PutAsync(SearchSettings settings, string origin)
        {
            var request = new HttpRequestMessage(HttpMethod.Put, "/brain/search/settings") { Content = JsonContent.Create(settings, BrainJson.Default.SearchSettings) };
            request.Headers.Add("Origin", origin);
            return await window.SendAsync(request);
        }
        Assert.Equal(HttpStatusCode.Forbidden, (await PutAsync(Tavily, "https://example.com")).StatusCode);
        Assert.False(File.Exists(Path.Combine(rig.DataPath, "search.json")));
        Assert.Equal(HttpStatusCode.NoContent, (await PutAsync(Tavily, rig.Server.Address)).StatusCode);
        var told = await window.GetStringAsync("/brain/search/settings");
        Assert.Contains("Tavily", told);
        Assert.DoesNotContain("secret-1", told);
        Assert.Contains("secret-1", await File.ReadAllTextAsync(Path.Combine(rig.DataPath, "search.json")));
        using var bad = await PutAsync(new(SearchService.Brave), rig.Server.Address);
        Assert.Equal((HttpStatusCode.BadRequest, "Enter your key for Brave."), (bad.StatusCode, await bad.Content.ReadAsStringAsync()));
        using var stranger = new HttpClient { BaseAddress = window.BaseAddress };
        Assert.Equal(HttpStatusCode.Unauthorized, (await stranger.GetAsync("/brain/search/settings")).StatusCode);
    }

    [Fact]
    public async Task An_assistant_has_it_only_when_somebody_searches()
    {
        var store = new Store(new());
        var service = new Service(() => Json(new { results = new[] { new { title = "A", url = "https://a.example.com/", content = "found" } } }));
        var tools = new OwnTools(TimeProvider.System, search: new WebSearch(new(service), store));
        Assert.DoesNotContain(await tools.ListAsync(), t => t.Name == WebSearch.Name);
        await store.WriteAsync(Tavily);
        Assert.True(Assert.Single(await tools.ListAsync([WebSearch.Name])).Risky); // so the user is asked first
        Assert.Contains("found", (await tools.UseAsync(WebSearch.Name, """{"query":"a"}""", default)).Text);
        Assert.True((await tools.UseAsync(WebSearch.Name, "{}", default)).Failed);
        Assert.Single(service.Asked);
    }
}
