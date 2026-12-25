using System.Text.RegularExpressions;
using BrainSpawn.TestTools;
using Microsoft.Playwright;

namespace BrainSpawn.Web.Tests;

/// <summary>Other people's tools in the browser, from a real MCP server at an address.</summary>
public class ToolsTests(Site site) : IClassFixture<Site>
{
    static Task GoAsync(IPage page, string hash) => page.EvaluateAsync("hash => location.hash = hash", hash);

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
        await Assertions.Expect(problem).ToContainTextAsync("begins with https:// or http://");
        await page.Locator("#server-address").FillAsync(shop.Address);
        await page.Locator("#server-secrets").FillAsync("open sesame");
        await save.ClickAsync();
        await Assertions.Expect(problem).ToHaveTextAsync("A header is written like Authorization: value.");
        await page.Locator("#server-secrets").FillAsync("Authorization: Bearer open sesame");
        await app.ShotAsync("tools-form" + kind);
        await save.ClickAsync();
        await Assertions.Expect(card.Locator("summary")).ToHaveTextAsync("8 tools", new() { Timeout = 30_000 });
        await card.Locator("summary").ClickAsync();
        await Assertions.Expect(card.Locator(".tool").First).ToContainTextAsync(new Regex("\\w"));
        await app.ShotAsync("tools" + kind);

        // It is still there after a reload. The key is kept and not shown, and stays when the user leaves it empty.
        await app.ReloadAsync();
        await Assertions.Expect(card.Locator("summary")).ToHaveTextAsync("8 tools", new() { Timeout = 60_000 });
        await page.GetByRole(AriaRole.Button, new() { Name = "Change My shop" }).ClickAsync();
        await Assertions.Expect(page.Locator("#server-secrets")).ToHaveValueAsync("Authorization: ");
        await save.ClickAsync();
        await Assertions.Expect(page.Locator("#server-form")).ToHaveCountAsync(0);
        await Assertions.Expect(card.Locator("summary")).ToHaveTextAsync("8 tools", new() { Timeout = 30_000 });

        await GoAsync(page, "#/assistants/new");
        await page.Locator("#assistant-name").FillAsync("Cal");
        var group = page.Locator(".tool-group");
        await Assertions.Expect(group.Locator("summary")).ToHaveTextAsync("My shop: 0 of 8");
        await group.Locator("summary").ClickAsync();
        await group.Locator("input[value=my-shop__add_note]").CheckAsync();
        await Assertions.Expect(group.Locator("summary")).ToHaveTextAsync("My shop: 1 of 8");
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
        await Assertions.Expect(page.Locator("#assistant-tools .tick", new() { HasText = "my-shop__add_note" })).ToContainTextAsync("Not here now");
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
            await page.GetByRole(AriaRole.Link, new() { Name = "Change Cal" }).ClickAsync();
            await Assertions.Expect(page.Locator("#assistant-tools input[value=calculate]")).ToBeVisibleAsync();
        }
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
        await Assertions.Expect(card.Locator("[role=alert]")).ToHaveTextAsync("Shop wants you to sign in, or a key.", new() { Timeout = 30_000 });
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
        await Assertions.Expect(card.Locator("[role=alert]")).ToHaveTextAsync("127.0.0.1 says that you did not agree.", new() { Timeout = 30_000 });

        await button.ClickAsync();
        var there = await AnswerAsync("#agree", close: false);
        await Assertions.Expect(card.Locator("summary")).ToHaveTextAsync("8 tools", new() { Timeout = 30_000 });
        Assert.DoesNotContain("code=", there.Url);
        await there.ReloadAsync(); // it is the app itself, and the answer is no longer in its address
        await Assertions.Expect(there.Locator("#composer")).ToBeVisibleAsync(new() { Timeout = 60_000 });
        await there.CloseAsync();
        await app.ShotAsync("tools-signed-in" + kind);

        // It stays, until the user signs out.
        await app.ReloadAsync();
        await Assertions.Expect(card.Locator("summary")).ToHaveTextAsync("8 tools", new() { Timeout = 60_000 });
        Assert.Equal(1, (await File.ReadAllLinesAsync(desk)).Count(l => l == "signed in"));
        await page.GetByRole(AriaRole.Button, new() { Name = "Sign out of Shop" }).ClickAsync();
        await Assertions.Expect(button).ToBeVisibleAsync(new() { Timeout = 30_000 });
        await Assertions.Expect(page.GetByRole(AriaRole.Button, new() { Name = "Sign out of Shop" })).ToHaveCountAsync(0);

        // Who comes back when nobody waits is told so.
        var late = await app.Context.NewPageAsync();
        await late.GotoAsync(page.Url.Split('#')[0] + "?code=1&state=2");
        await Assertions.Expect(late.Locator("#signed-in")).ToContainTextAsync("Nobody waits for this any more", new() { Timeout = 60_000 });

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
        await Assertions.Expect(card.Locator("[role=alert]")).ToContainTextAsync("Calculate cannot be reached at " + shop.Address, new() { Timeout = 30_000 });
        await app.ShotAsync("tools-unreachable");
        await using var back = await ToolsRig.ServeAsync(port: new Uri(shop.Address).Port);
        await page.GetByRole(AriaRole.Button, new() { Name = "Look again at Calculate" }).ClickAsync();
        await Assertions.Expect(card.Locator("summary")).ToHaveTextAsync("8 tools", new() { Timeout = 30_000 });
        await GoAsync(page, "#/assistants/new");
        await Assertions.Expect(page.Locator(".tool-group summary")).ToHaveTextAsync("Calculate: 0 of 8");
        await page.Locator("#assistant-tools input[value=calculate]").CheckAsync();
        await Assertions.Expect(page.Locator(".tool-group summary")).ToHaveTextAsync("Calculate: 0 of 8");
    }
}
