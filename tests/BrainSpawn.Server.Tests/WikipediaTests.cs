using System.Net;
using System.Text.Json;
using BrainSpawn.Brain;

namespace BrainSpawn.Server.Tests;

/// <summary>Looking things up in Wikipedia, against answers in its own form. Nothing here reaches the real one.</summary>
public class WikipediaTests
{
    sealed class Wiki(Func<Uri, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<Uri> Asked { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken stop)
        {
            await Task.Delay(1, stop);
            lock (Asked) Asked.Add(request.RequestUri!);
            return answer(request.RequestUri!);
        }
    }

    static HttpResponseMessage Json(object what) => new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(what)) };
    static HttpResponseMessage Pages(params object[] pages) => Json(new { batchcomplete = true, query = new { pages } });
    static object Hit(int index, string title, string intro) => new { pageid = index, title, index, extract = intro, fullurl = "https://en.wikipedia.org/wiki/" + title };
    static bool IsSearch(Uri asked) => asked.Query.Contains("generator=search");
    static readonly string Long = string.Join("\n", Enumerable.Range(0, 400).Select(i => i == 300 ? "The lighthouse was painted red in 1911." : $"Sentence number {i} tells something about the weather there."));

    [Fact]
    public async Task What_fits_to_the_question_is_told_with_its_sources()
    {
        var wiki = new Wiki(asked => IsSearch(asked)
            ? Pages(Hit(2, "Second", "The second one."), Hit(1, "First", "First is an island."), Hit(3, "Third", "The third one.")) // not in their order, as it really is
            : Pages(new { title = "x", extract = asked.Query.Contains("titles=First") ? "First is an island.\n" + Long : "The second one is short." }));
        var result = await new Wikipedia(new(wiki), "de-AT").LookUpAsync("""{"query":"When was the lighthouse painted & by whom?"}""", default);
        Assert.False(result.Failed);
        Assert.Contains("painted red in 1911", result.Text); // from the middle of a long article
        Assert.Contains("First is an island.", result.Text);
        Assert.Contains("The second one is short.", result.Text);
        Assert.Contains("The third one.", result.Text);
        Assert.InRange(result.Text.Length, 100, 6000);
        Assert.Equal(["First", "Second", "Third"], result.Sources!.Select(s => s.Title));
        Assert.Equal("https://en.wikipedia.org/wiki/First", result.Sources![0].Address);
        Assert.Equal(3, wiki.Asked.Count); // the search and two articles
        Assert.All(wiki.Asked, asked => Assert.Equal(("https", "de.wikipedia.org"), (asked.Scheme, asked.Host)));
        Assert.Contains("gsrsearch=When%20was%20the%20lighthouse%20painted%20%26%20by%20whom%3F&", wiki.Asked[0].AbsoluteUri);
    }

    [Fact]
    public async Task What_the_users_own_does_not_have_is_looked_for_in_the_english_one()
    {
        var wiki = new Wiki(asked => asked.Host.StartsWith("de") ? Json(new { batchcomplete = true }) : IsSearch(asked) ? Pages(Hit(1, "First", "First is an island.")) : Pages(new { title = "First", extract = "First is an island." }));
        Assert.Contains("an island", (await new Wikipedia(new(wiki), "de").LookUpAsync("""{"query":"First"}""", default)).Text);
        Assert.Equal(["de.wikipedia.org", "en.wikipedia.org", "en.wikipedia.org"], wiki.Asked.Select(a => a.Host));

        var none = new Wiki(_ => Json(new { batchcomplete = true }));
        var result = await new Wikipedia(new(none), "en").LookUpAsync("""{"query":"xyzzy"}""", default);
        Assert.Equal(("Wikipedia has nothing about \"xyzzy\".", false), (result.Text, result.Failed));
        Assert.Single(none.Asked);
    }

    [Theory]
    [InlineData("evil.example/x?", "en.wikipedia.org")]
    [InlineData("", "en.wikipedia.org")]
    [InlineData(null, "en.wikipedia.org")]
    [InlineData("PT_br", "pt.wikipedia.org")]
    public async Task The_language_cannot_lead_anywhere_else(string? language, string host)
    {
        var wiki = new Wiki(asked => IsSearch(asked) ? Pages(Hit(1, "First", "First is an island.")) : Pages());
        await new Wikipedia(new(wiki), language).LookUpAsync("""{"query":"First"}""", default);
        Assert.All(wiki.Asked, asked => Assert.Equal(host, asked.Host));
    }

    [Fact]
    public async Task What_goes_wrong_is_said()
    {
        async Task<ToolResult> AskAsync(Func<Uri, HttpResponseMessage> answer, string arguments = """{"query":"First"}""") => await new Wikipedia(new(new Wiki(answer))).LookUpAsync(arguments, default);
        Assert.Equal((true, true), (await AskAsync(_ => new(HttpStatusCode.TooManyRequests)) is { Failed: true } many && many.Text.Contains("too many"), (await AskAsync(_ => new(HttpStatusCode.BadGateway))).Failed));
        Assert.True((await AskAsync(_ => throw new HttpRequestException("no network"))) is { Failed: true } lost && lost.Text.Contains("no network"));
        Assert.True((await AskAsync(_ => new(HttpStatusCode.OK) { Content = new StringContent("<html>") })).Failed);
        foreach (var arguments in new[] { "{}", "[]", """{"query":"  "}""" }) Assert.True((await AskAsync(_ => throw new InvalidOperationException("nothing may be asked"), arguments)).Failed, arguments);
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new Wikipedia(new(new Wiki(_ => Pages()))).LookUpAsync("""{"query":"First"}""", stop.Token));
    }
}
