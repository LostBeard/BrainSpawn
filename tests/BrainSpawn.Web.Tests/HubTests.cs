using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Playwright;

namespace BrainSpawn.Web.Tests;

/// <summary>TJ, 2026-12-28: what Unsloth's Model Hub has and the Models page lacked: tabs, favorites, newest and trending, and more about a found model.</summary>
public class HubTests(Site site) : IClassFixture<Site>
{
    static readonly Dictionary<string, string> Free = new() { ["Access-Control-Allow-Origin"] = "*" };

    const string Readme = """
        ---
        license: apache-2.0
        base_model:
        - Maker/Original-2B
        ---
        <!-- a note to themselves -->
        <div align="center">
          <img src="https://example.com/banner.png" width="400">
          <h1>Welcome to <b>Fresh</b></h1>
          <a href="https://example.com/chat"><img src="https://example.com/badge.svg"></a>
          <p>Read the <a href="https://example.com/guide">guide</a>.</p>
        </div>

        [![Badge](https://example.com/one.svg)](https://example.com/one)

        It understands **pictures**.

        ```html
        <div>stays</div>
        ```

        """;

    static object Repo(string id, int downloads, double trending, string made, string? license, bool eyes) => new
    {
        id, downloads, likes = 12, gated = false, pipeline_tag = "text-generation", lastModified = "2026-12-20T10:00:00.000Z", createdAt = made + "T10:00:00.000Z", trendingScore = trending,
        tags = license is null ? new[] { "gguf" } : ["gguf", "license:" + license],
        siblings = eyes ? new[] { new { rfilename = "a-Q4_K_M.gguf" }, new { rfilename = "mmproj-F16.gguf" } } : [new { rfilename = "a-Q4_K_M.gguf" }],
        gguf = new { architecture = "qwen3", context_length = 40960, total = 1_000_000_000L, chat_template = "<|im_start|>" },
    };

    static async Task<List<string>> PretendAsync(AppRig app)
    {
        var asked = new List<string>();
        var (old, liked, fresh) = (Repo("ada/Old-1B-GGUF", 900, 1, "2025-02-01", "mit", false), Repo("ada/Liked-1B-GGUF", 500, 7.5, "2026-03-01", null, false), Repo("bob/Fresh-1B-GGUF", 3, 90, "2026-12-27", "apache-2.0", true));
        await app.Page.RouteAsync("https://huggingface.co/**", route => route.AbortAsync());
        await app.Page.RouteAsync("https://huggingface.co/api/models?*", route =>
        {
            var sort = Regex.Match(route.Request.Url, "sort=([a-zA-Z]+)").Groups[1].Value;
            lock (asked) asked.Add(sort);
            return route.FulfillAsync(new() { ContentType = "application/json", Headers = Free, Body = JsonSerializer.Serialize(sort == "downloads" ? new[] { old, liked } : [fresh, liked]) });
        });
        await app.Page.RouteAsync("https://huggingface.co/api/models/*/*/tree/**", route => route.FulfillAsync(new() { ContentType = "application/json", Headers = Free, Body = """[{"type":"file","path":"a-Q4_K_M.gguf","size":700000000}]""" }));
        await app.Page.RouteAsync("https://huggingface.co/*/*/raw/main/README.md", route => route.FulfillAsync(new() { ContentType = "text/plain", Headers = Free, Body = Readme }));
        return asked;
    }

    [Theory]
    [InlineData(1920)]
    [InlineData(390)]
    public async Task The_newest_are_asked_for_and_a_found_model_tells_about_itself(int width)
    {
        await using var app = await AppRig.OpenAsync(site, "models", ColorScheme.Dark, width, width < 500 ? 780 : 1000, width < 500);
        var asked = await PretendAsync(app);
        await app.Page.Locator("#search").FillAsync("anything");
        await app.Page.Locator("#search").PressAsync("Enter");
        var rows = app.Page.Locator("#results [data-repo] > .switch strong");
        async Task AreAsync(params string[] names) => await Assertions.Expect(rows).ToHaveTextAsync(names.Select(n => new Regex("^" + n)).ToArray(), new() { Timeout = 20_000 });
        async Task ChooseAsync(string what, string label) => await app.Page.Locator("#" + what).SelectOptionAsync(new SelectOptionValue { Label = label });
        await AreAsync("Old", "Liked");

        await ChooseAsync("sort", "Newest"); // it has hardly any downloads yet, so the first answer did not hold it
        await AreAsync("Fresh", "Liked", "Old");
        await Assertions.Expect(app.Page.Locator("#results")).ToContainTextAsync("published Dec 27, 2026");
        await ChooseAsync("sort", "Trending");
        await AreAsync("Fresh", "Liked", "Old");
        await ChooseAsync("sort", "Most downloaded");
        await AreAsync("Old", "Liked", "Fresh");
        await ChooseAsync("sort", "Newest");
        lock (asked) Assert.Equal(["downloads", "createdAt", "trendingScore"], asked); // each once

        Assert.Equal(["Any", "Apache 2.0 (1)", "MIT (1)", "Not stated (1)"], (await app.Page.Locator("#only-license option").AllInnerTextsAsync()).Order(StringComparer.Ordinal));
        await ChooseAsync("only-license", "Not stated (1)");
        await AreAsync("Liked");
        await app.Page.Locator("#show-all").ClickAsync();
        await app.Page.Locator("#wishes").GetByRole(AriaRole.Button, new() { Name = "Can see pictures" }).ClickAsync();
        await AreAsync("Fresh");

        await app.Page.Locator("#results").GetByRole(AriaRole.Button, new() { Name = "Choose a version" }).ClickAsync();
        var pane = app.Page.Locator("#results .files");
        await Assertions.Expect(pane.Locator("[data-model]")).ToHaveCountAsync(1, new() { Timeout = 20_000 });
        foreach (var fact in new[] { "Can see pictures", "License: Apache 2.0", "Published Dec 27, 2026", "Updated Dec 20, 2026", "3 downloads a month", "12 likes", "Made from Maker/Original-2B" })
            await Assertions.Expect(pane.Locator("[data-facts]")).ToContainTextAsync(fact);
        var about = pane.Locator("[data-about] .prose");
        await Assertions.Expect(about.Locator("h2")).ToHaveTextAsync("Welcome to Fresh");
        await Assertions.Expect(about.GetByRole(AriaRole.Link)).ToHaveTextAsync(["guide"]); // neither banners nor badges
        await Assertions.Expect(about.Locator("img")).ToHaveCountAsync(0);
        await Assertions.Expect(about.Locator("pre")).ToHaveTextAsync("<div>stays</div>");
        await Assertions.Expect(about).Not.ToContainTextAsync(new Regex("themselves|base_model|align|Badge"));
        await about.ScrollIntoViewIfNeededAsync();
        await app.ShotAsync($"hub-found-{width}");
        Assert.Equal(0, await app.Page.EvaluateAsync<int>("Math.max(...[document.documentElement, document.querySelector('main')].map(e => e.scrollWidth - e.clientWidth))"));

        // The user's own models are one click away, and what was found is still there afterwards.
        await app.Page.Locator("#search-close").ClickAsync();
        await Assertions.Expect(app.Page.Locator("#models")).ToBeVisibleAsync();
        await Assertions.Expect(app.Page.Locator("#results")).ToHaveCountAsync(0);
        await app.Page.Locator("#browse").ClickAsync();
        await AreAsync("Fresh");
        lock (asked) Assert.Equal(3, asked.Count);
    }

    [Theory]
    [InlineData(1920)]
    [InlineData(390)]
    public async Task Favorites_come_first_and_stay(int width)
    {
        const string Name = "qwen3:1.7b-q8_0";
        await using var app = await AppRig.OpenAsync(site, "models", ColorScheme.Light, width, width < 500 ? 780 : 1000, width < 500);
        var row = app.Page.Locator($"[data-model='{Name}']");
        await Assertions.Expect(app.Page.Locator("#favorite-models")).ToHaveCountAsync(0);
        await row.GetByRole(AriaRole.Button, new() { NameRegex = new("^Favorite") }).ClickAsync();
        await Assertions.Expect(app.Page.Locator($"#favorite-models [data-model='{Name}']")).ToBeVisibleAsync();
        await Assertions.Expect(row).ToHaveCountAsync(1); // not in two places
        await app.Page.EvaluateAsync("document.querySelector('main').scrollTo(0, 0)");
        await app.ShotAsync($"hub-favorites-{width}");

        await app.ReloadAsync();
        await Assertions.Expect(app.Page.Locator($"#favorite-models [data-model='{Name}']")).ToBeVisibleAsync(new() { Timeout = 60_000 });
        await app.Page.EvaluateAsync("location.hash = '#/'");
        await Assertions.Expect(app.Page.Locator("#model optgroup[label=Favorites] option")).ToHaveAttributeAsync("value", Name, new() { Timeout = 60_000 });
        await Assertions.Expect(app.Page.Locator($"#model option[value='{Name}']")).ToHaveCountAsync(1);
        await app.Page.Locator("#model").SelectOptionAsync(Name);
        await Assertions.Expect(app.Page.Locator("#model")).ToHaveValueAsync(Name);

        await app.Page.EvaluateAsync("location.hash = '#/models'");
        await row.GetByRole(AriaRole.Button, new() { NameRegex = new("^Favorite") }).ClickAsync();
        await Assertions.Expect(app.Page.Locator("#favorite-models")).ToHaveCountAsync(0);
        await Assertions.Expect(app.Page.Locator($"#models [data-model='{Name}']")).ToBeVisibleAsync();
        app.AssertClean();
    }
}
