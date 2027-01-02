using System.Text.RegularExpressions;
using BrainSpawn.TestTools;
using Microsoft.Playwright;

namespace BrainSpawn.Web.Tests;

/// <summary>Other people's tools in the browser, from a real MCP server at an address.</summary>
public class ToolsTests(Site site) : IClassFixture<Site>
{
    static Task GoAsync(IPage page, string hash) => page.EvaluateAsync("hash => location.hash = hash", hash);

    /// <summary>The service itself is not asked: the test answers in its form, and once as it does to a wrong key.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_search_service_is_chosen_tried_and_removed(bool phone)
    {
        await using var app = await AppRig.OpenAsync(site, "tools", phone ? ColorScheme.Light : ColorScheme.Dark, phone ? 360 : 1280, phone ? 740 : 860, phone);
        var (page, kind, asked) = (app.Page, phone ? "-phone" : "", new List<string?>());
        await page.RouteAsync("https://api.tavily.com/**", route =>
        {
            var headers = new Dictionary<string, string> { ["access-control-allow-origin"] = "*", ["access-control-allow-headers"] = "authorization,content-type" };
            if (route.Request.Method == "OPTIONS") return route.FulfillAsync(new() { Status = 200, Headers = headers });
            var key = route.Request.Headers.GetValueOrDefault("authorization");
            lock (asked) asked.Add(key);
            return key == "Bearer good-key"
                ? route.FulfillAsync(new() { ContentType = "application/json", Headers = headers, Body = """{"results":[{"title":"Sunny","url":"https://weather.example.com/","content":"It is sunny."}]}""" })
                : route.FulfillAsync(new() { Status = 401, ContentType = "application/json", Headers = headers, Body = "{}" });
        });
        var (service, key, save, problem, done) = (page.Locator("#search-service"), page.Locator("#search-key"), page.Locator("#search-save"), page.Locator("#search-problem"), page.Locator("#search-done"));
        await Assertions.Expect(page.Locator("#web-search[data-looked=yes]")).ToBeVisibleAsync();
        await Assertions.Expect(service).ToHaveValueAsync("None");
        await Assertions.Expect(service.Locator("option[value=Brave]")).ToHaveCountAsync(0); // it answers no page in a browser
        await app.ShotAsync("tools-search-none" + kind);
        await service.SelectOptionAsync("Tavily");
        await save.ClickAsync();
        await Assertions.Expect(problem).ToHaveTextAsync("Enter your key for Tavily.");
        await key.FillAsync("bad-key");
        await save.ClickAsync();
        await Assertions.Expect(done).ToContainTextAsync("Saved.");
        await page.Locator("#search-try").ClickAsync();
        await Assertions.Expect(problem).ToContainTextAsync("Tavily did not accept the key");
        await key.FillAsync("good-key");
        await save.ClickAsync();
        await Assertions.Expect(done).ToContainTextAsync("Saved.");
        await page.Locator("#search-try").ClickAsync();
        await Assertions.Expect(done).ToHaveTextAsync("It works: 1 result for \"weather\".");
        await app.ShotAsync("tools-search" + kind);
        lock (asked) Assert.Equal(["Bearer bad-key", "Bearer good-key"], asked);

        await app.ReloadAsync(); // kept, and the key is not shown
        await Assertions.Expect(service).ToHaveValueAsync("Tavily");
        await Assertions.Expect(key).ToHaveValueAsync("");
        await Assertions.Expect(key).ToHaveAttributeAsync("placeholder", new Regex("^Saved"));
        await service.SelectOptionAsync("None");
        await save.ClickAsync();
        await Assertions.Expect(done).ToContainTextAsync("don't search the web");
        Assert.Null(await page.EvaluateAsync<string?>("localStorage.getItem('brainspawn.search')"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_server_is_added_changed_given_to_an_assistant_and_removed(bool phone)
    {
        await using var shop = await ToolsRig.ServeAsync(key: "open sesame");
        await using var app = await AppRig.OpenAsync(site, "tools", phone ? ColorScheme.Light : ColorScheme.Dark, phone ? 360 : 1280, phone ? 740 : 860, phone);
        var (page, kind) = (app.Page, phone ? "-phone" : "");
        var (problem, save, card) = (page.Locator("#server-problem"), page.Locator("#server-save"), page.Locator("[data-server='My shop']"));
        await Assertions.Expect(page.Locator("#tools")).ToContainTextAsync("None yet");
        await page.Locator("#add-server").ClickAsync();
        await Assertions.Expect(page.Locator("#is-program")).ToHaveCountAsync(0); // a browser cannot start any
        await Assertions.Expect(save).ToBeDisabledAsync();
        await page.Locator("#server-name").FillAsync("My shop");
        await page.Locator("#server-address").FillAsync("example.com/mcp");
        await save.ClickAsync();
        await page.Locator("#server-address").FillAsync("ftp://example.com/mcp"); // the first one the browser itself refuses
        await save.ClickAsync();
        await Assertions.Expect(problem).ToContainTextAsync("starts with https:// or http://");
        await page.Locator("#server-address").FillAsync(shop.Address);
        await page.Locator("#server-secrets").FillAsync("open sesame");
        await save.ClickAsync();
        await Assertions.Expect(problem).ToHaveTextAsync("Write headers like this: Authorization: value");
        await page.Locator("#server-secrets").FillAsync("Authorization: Bearer open sesame");
        await app.ShotAsync("tools-form" + kind);
        await save.ClickAsync();
        await Assertions.Expect(card.Locator("summary")).ToHaveTextAsync("9 tools", new() { Timeout = 30_000 });
        await card.Locator("summary").ClickAsync();
        await Assertions.Expect(card.Locator(".tool").First).ToContainTextAsync(new Regex("\\w"));
        await app.ShotAsync("tools" + kind);

        // It is still there after a reload. The key is kept and not shown, and stays when the user leaves it empty.
        await app.ReloadAsync();
        await Assertions.Expect(card.Locator("summary")).ToHaveTextAsync("9 tools", new() { Timeout = 60_000 });
        await page.GetByRole(AriaRole.Button, new() { Name = "Edit My shop" }).ClickAsync();
        await Assertions.Expect(page.Locator("#server-secrets")).ToHaveValueAsync("Authorization: ");
        await save.ClickAsync();
        await Assertions.Expect(page.Locator("#server-form")).ToHaveCountAsync(0);
        await Assertions.Expect(card.Locator("summary")).ToHaveTextAsync("9 tools", new() { Timeout = 30_000 });

        await GoAsync(page, "#/assistants/new");
        await page.Locator("#assistant-name").FillAsync("Cal");
        var group = page.Locator(".tool-group");
        await Assertions.Expect(group.Locator("summary")).ToHaveTextAsync("My shop: 0 of 9");
        await group.Locator("summary").ClickAsync();
        await group.Locator("input[value=my-shop__add_note]").CheckAsync();
        await Assertions.Expect(group.Locator("summary")).ToHaveTextAsync("My shop: 1 of 9");
        await page.Locator("#assistant-permission").SelectOptionAsync("NeverAsk");
        await Assertions.Expect(page.Locator("#never-asked")).ToBeVisibleAsync();
        await group.ScrollIntoViewIfNeededAsync();
        await app.ShotAsync("assistant-tools-server" + kind);
        await page.Locator("#assistant-permission").SelectOptionAsync("AskWhenRisky");
        await page.Locator("#assistant-save").ClickAsync();
        await Assertions.Expect(page.Locator("[data-assistant=Cal]")).ToBeVisibleAsync();

        // Off: the assistant keeps what was ticked. Removed: it does not.
        await GoAsync(page, "#/tools");
        await card.Locator("input[type=checkbox]").UncheckAsync();
        await Assertions.Expect(card).ToContainTextAsync("Off");
        await OpenCalAsync();
        await Assertions.Expect(page.Locator("#assistant-tools .tick", new() { HasText = "my-shop__add_note" })).ToContainTextAsync("Unavailable");
        await GoAsync(page, "#/tools");
        await page.GetByRole(AriaRole.Button, new() { Name = "Remove My shop" }).ClickAsync();
        await app.ShotAsync("tools-remove" + kind);
        await page.Locator("#remove-agree").ClickAsync();
        await Assertions.Expect(page.Locator("#tools")).ToContainTextAsync("None yet");
        await OpenCalAsync();
        await Assertions.Expect(page.Locator("#assistant-tools input:checked")).ToHaveCountAsync(0);
        app.AssertClean();

        async Task OpenCalAsync()
        {
            await GoAsync(page, "#/assistants");
            await page.GetByRole(AriaRole.Link, new() { Name = "Edit Cal" }).ClickAsync();
            await Assertions.Expect(page.Locator("#assistant-tools input[value=calculate]")).ToBeVisibleAsync();
        }
    }

    /// <summary>The server and the page are real. The words of the model are written down here, because a small one doesn't call a tool each time, and that is not the question.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_picture_from_a_server_is_shown_in_the_answer(bool phone)
    {
        await using var shop = await ToolsRig.ServeAsync();
        await using var app = await AppRig.OpenAsync(site, "tools", phone ? ColorScheme.Light : ColorScheme.Dark, phone ? 360 : 1280, phone ? 740 : 860, phone);
        var (page, kind, questions) = (app.Page, phone ? "-phone" : "", new List<string>());
        await app.Context.RouteAsync("https://models.example.com/v1/**", async route =>
        {
            var headers = new Dictionary<string, string> { ["access-control-allow-origin"] = "*", ["access-control-allow-headers"] = "*" };
            if (route.Request.Method == "OPTIONS") { await route.FulfillAsync(new() { Status = 204, Headers = headers }); return; }
            if (route.Request.Url.EndsWith("/models", StringComparison.Ordinal)) { await route.FulfillAsync(new() { Headers = headers, ContentType = "application/json", Body = """{"object":"list","data":[{"id":"caller","object":"model"}]}""" }); return; }
            lock (questions) questions.Add(route.Request.PostData ?? "");
            var words = questions.Count == 1
                ? """{"choices":[{"index":0,"delta":{"role":"assistant","tool_calls":[{"index":0,"id":"a1","type":"function","function":{"name":"shop__take_picture","arguments":"{}"}}]}}]}"""
                : """{"choices":[{"index":0,"delta":{"role":"assistant","content":"The shop is open, as you can see."}}]}""";
            await route.FulfillAsync(new() { Headers = headers, ContentType = "text/event-stream", Body = $"data: {words}\n\ndata: {{\"choices\":[{{\"index\":0,\"delta\":{{}},\"finish_reason\":\"{(questions.Count == 1 ? "tool_calls" : "stop")}\"}}]}}\n\ndata: [DONE]\n\n" });
        });
        await page.Locator("#add-server").ClickAsync();
        await page.Locator("#server-name").FillAsync("Shop");
        await page.Locator("#server-address").FillAsync(shop.Address);
        await page.Locator("#server-save").ClickAsync();
        await Assertions.Expect(page.Locator("[data-server=Shop] summary")).ToHaveTextAsync("9 tools", new() { Timeout = 30_000 });
        await GoAsync(page, "#/models");
        await page.Locator("#add-provider").ClickAsync();
        await page.Locator("#provider-name").FillAsync("Example");
        await page.Locator("#provider-address").FillAsync("https://models.example.com/v1");
        await page.Locator("#provider-look").ClickAsync();
        await page.Locator("#provider-models input").First.CheckAsync();
        await page.Locator("#provider-save").ClickAsync();
        await page.Locator("[data-provider]").GetByRole(AriaRole.Button, new() { Name = "Use", Exact = true }).ClickAsync();
        await GoAsync(page, "#/assistants/new");
        await page.Locator("#assistant-name").FillAsync("Ann");
        await page.Locator(".tool-group summary").ClickAsync();
        await page.Locator("input[value=shop__take_picture]").CheckAsync();
        await page.Locator("#assistant-save").ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Chat with Ann" }).ClickAsync();

        await page.Locator("#composer").FillAsync("Show me the shop");
        await page.Locator("#send").ClickAsync();
        var answer = page.Locator(".message.assistant").Last;
        await Assertions.Expect(answer).ToContainTextAsync("The shop is open, as you can see.", new() { Timeout = 30_000 });
        await Assertions.Expect(answer.Locator(".made-file figcaption span")).ToHaveTextAsync(["picture.png", "picture 2.png", "price list.pdf"]);
        Assert.Equal(120, await answer.Locator(".made-file img").First.EvaluateAsync<int>("async i => { await i.decode(); return i.naturalWidth; }"));
        Assert.Contains("The user now sees: picture.png", questions[1]);
        await answer.ScrollIntoViewIfNeededAsync();
        await app.ShotAsync("tools-picture" + kind);

        await app.ReloadAsync(); // it stays with the answer
        if (phone) await page.Locator(".topbar .only-small").ClickAsync();
        await page.Locator(".chats a", new() { HasText = "Show me the shop" }).ClickAsync();
        await Assertions.Expect(page.Locator(".made-file img")).ToHaveCountAsync(2, new() { Timeout = 30_000 });
        var download = await page.RunAndWaitForDownloadAsync(() => page.GetByRole(AriaRole.Button, new() { Name = "Save price list.pdf as a file" }).ClickAsync());
        Assert.Equal("price list.pdf", download.SuggestedFilename);
        Assert.Equal([37, 80, 68, 70, 0, 1], await File.ReadAllBytesAsync(await download.PathAsync()));
        app.AssertClean();
    }

    /// <summary>With real tabs: the user goes to the server's page, agrees there, and finds BrainSpawn as they left it.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_user_signs_in_to_a_server_in_another_tab(bool phone)
    {
        var desk = Path.GetTempFileName();
        await using var shop = await ToolsRig.ServeAsync(signIn: "yes", desk: desk);
        await using var app = await AppRig.OpenAsync(site, "tools", phone ? ColorScheme.Light : ColorScheme.Dark, phone ? 360 : 1280, phone ? 740 : 860, phone);
        var (page, kind, card) = (app.Page, phone ? "-phone" : "", app.Page.Locator("[data-server=Shop]"));
        await page.Locator("#add-server").ClickAsync();
        await page.Locator("#server-name").FillAsync("Shop");
        await page.Locator("#server-address").FillAsync(shop.Address);
        await page.Locator("#server-save").ClickAsync();
        await Assertions.Expect(card.Locator("[role=alert]")).ToHaveTextAsync("Shop needs you to sign in or enter a key.", new() { Timeout = 30_000 });
        await app.ShotAsync("tools-sign-in" + kind);
        Assert.Equal("", await File.ReadAllTextAsync(desk)); // nobody has introduced themselves for the user

        // They change their mind, first here and then there.
        var (button, link) = (page.GetByRole(AriaRole.Button, new() { Name = "Sign in to Shop" }), page.Locator("#sign-in-page"));
        await button.ClickAsync();
        await Assertions.Expect(link).ToHaveTextAsync("Go to 127.0.0.1", new() { Timeout = 30_000 });
        await app.ShotAsync("tools-sign-in-there" + kind);
        await page.Locator("#sign-in-stop").ClickAsync();
        await Assertions.Expect(button).ToBeVisibleAsync(new() { Timeout = 30_000 });
        await button.ClickAsync();
        await AnswerAsync("#refuse");
        await Assertions.Expect(card.Locator("[role=alert]")).ToHaveTextAsync("127.0.0.1 reports that you didn't agree.", new() { Timeout = 30_000 });

        await button.ClickAsync();
        var there = await AnswerAsync("#agree", close: false);
        await Assertions.Expect(card.Locator("summary")).ToHaveTextAsync("9 tools", new() { Timeout = 30_000 });
        Assert.DoesNotContain("code=", there.Url);
        await there.ReloadAsync(); // it is the app itself, and the answer is no longer in its address
        await Assertions.Expect(there.Locator("#composer")).ToBeVisibleAsync(new() { Timeout = 60_000 });
        await there.CloseAsync();
        await app.ShotAsync("tools-signed-in" + kind);

        // It stays, until the user signs out.
        await app.ReloadAsync();
        await Assertions.Expect(card.Locator("summary")).ToHaveTextAsync("9 tools", new() { Timeout = 60_000 });
        Assert.Equal(1, (await File.ReadAllLinesAsync(desk)).Count(l => l == "signed in"));
        await page.GetByRole(AriaRole.Button, new() { Name = "Sign out of Shop" }).ClickAsync();
        await Assertions.Expect(button).ToBeVisibleAsync(new() { Timeout = 30_000 });
        await Assertions.Expect(page.GetByRole(AriaRole.Button, new() { Name = "Sign out of Shop" })).ToHaveCountAsync(0);

        // Who comes back when nobody waits is told so.
        var late = await app.Context.NewPageAsync();
        await late.GotoAsync(page.Url.Split('#')[0] + "?code=1&state=2");
        await Assertions.Expect(late.Locator("#signed-in")).ToContainTextAsync("This sign-in has expired", new() { Timeout = 60_000 });

        async Task<IPage> AnswerAsync(string what, bool close = true)
        {
            var other = await app.Context.RunAndWaitForPageAsync(() => link.ClickAsync(new() { Timeout = 30_000 }));
            await other.Locator(what).ClickAsync();
            await Assertions.Expect(other.Locator("#signed-in[data-brought=yes]")).ToContainTextAsync("You can close this tab", new() { Timeout = 60_000 });
            if (close) await other.CloseAsync();
            return other;
        }
    }

    /// <summary>The server is called like one of BrainSpawn's own tools. That must not matter anywhere.</summary>
    [Fact]
    public async Task What_cannot_be_reached_says_why_and_can_be_tried_again()
    {
        var shop = await ToolsRig.ServeAsync();
        await shop.DisposeAsync();
        await using var app = await AppRig.OpenAsync(site, "tools");
        var page = app.Page;
        await page.Locator("#add-server").ClickAsync();
        await page.Locator("#paste summary").ClickAsync();
        await page.Locator("#server-json").FillAsync("{ \"mcpServers\": { \"shop\": { \"command\": \"npx\" } } }");
        await page.Locator("#read-json").ClickAsync();
        await page.Locator("#server-json").FillAsync($"{{ \"mcpServers\": {{ \"Calculate\": {{ \"url\": \"{shop.Address}\" }} }} }}");
        await page.Locator("#read-json").ClickAsync();
        await Assertions.Expect(page.Locator("#server-name")).ToHaveValueAsync("Calculate");
        await Assertions.Expect(page.Locator("#server-address")).ToHaveValueAsync(shop.Address);
        await page.Locator("#server-save").ClickAsync();
        var card = page.Locator("[data-server=Calculate]");
        await Assertions.Expect(card.Locator("[role=alert]")).ToContainTextAsync("Calculate can't be reached at " + shop.Address, new() { Timeout = 30_000 });
        await app.ShotAsync("tools-unreachable");
        await using var back = await ToolsRig.ServeAsync(port: new Uri(shop.Address).Port);
        await page.GetByRole(AriaRole.Button, new() { Name = "Refresh Calculate" }).ClickAsync();
        await Assertions.Expect(card.Locator("summary")).ToHaveTextAsync("9 tools", new() { Timeout = 30_000 });
        await GoAsync(page, "#/assistants/new");
        await Assertions.Expect(page.Locator(".tool-group summary")).ToHaveTextAsync("Calculate: 0 of 9");
        await page.Locator("#assistant-tools input[value=calculate]").CheckAsync();
        await Assertions.Expect(page.Locator(".tool-group summary")).ToHaveTextAsync("Calculate: 0 of 9");
    }
}
