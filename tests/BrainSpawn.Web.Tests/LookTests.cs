using Microsoft.Playwright;

namespace BrainSpawn.Web.Tests;

public class LookTests(Site site) : IClassFixture<Site>
{
    static readonly string[] Routes = ["", "assistants", "models", "create", "train", "library", "hive", "device", "settings"];

    [Theory]
    [InlineData(ColorScheme.Dark, false)]
    [InlineData(ColorScheme.Light, false)]
    [InlineData(ColorScheme.Dark, true)]
    [InlineData(ColorScheme.Light, true)]
    public async Task Every_page_opens_from_the_menu_fits_and_is_readable(ColorScheme scheme, bool phone)
    {
        var label = $"{(phone ? "phone" : "desktop")}-{scheme.ToString().ToLowerInvariant()}";
        await using var app = await AppRig.OpenAsync(site, scheme: scheme, width: phone ? 390 : 1280, height: phone ? 780 : 860, phone: phone);
        var wrong = new List<string>();
        foreach (var route in Routes)
        {
            if (phone)
            {
                await app.Page.GetByRole(AriaRole.Button, new() { Name = "Open the menu" }).ClickAsync();
                await app.Page.WaitForTimeoutAsync(250);
                if (route == "") await app.ShotAsync($"{label}-menu");
            }
            await app.Page.Locator($".sidebar .item[href='#/{route}']").ClickAsync();
            await Assertions.Expect(app.Page.Locator(".sidebar .item.active")).ToHaveAttributeAsync("href", "#/" + route);
            await Assertions.Expect(app.Page.Locator("main h1")).ToBeVisibleAsync();
            if (phone) await Assertions.Expect(app.Page.Locator(".sidebar")).ToBeHiddenAsync();
            var overflow = await app.Page.EvaluateAsync<int>("Math.max(...[document.documentElement, document.querySelector('main')].map(e => e.scrollWidth - e.clientWidth))");
            if (overflow > 0) wrong.Add($"{route}: {overflow}px too wide");
            wrong.AddRange((await app.Page.EvaluateAsync<string[]>("[...document.querySelectorAll('.card > .note + .actions')].filter(a => a.getBoundingClientRect().top - a.previousElementSibling.getBoundingClientRect().bottom < 8).map(a => a.innerText.trim())")).Select(b => $"{route}: the button '{b}' touches the text above it"));
            wrong.AddRange((await app.Page.EvaluateAsync<string[]>(Contrast.Script)).Select(p => $"{(route == "" ? "home" : route)}: {p}"));
            await app.ShotAsync($"{label}-{(route == "" ? "home" : route)}");
        }
        Assert.True(wrong.Count == 0, string.Join('\n', wrong));
        app.AssertClean();
    }

    [Fact]
    public async Task The_sidebar_hides_and_stays_hidden_after_a_reload()
    {
        await using var app = await AppRig.OpenAsync(site);
        await app.Page.GetByRole(AriaRole.Button, new() { Name = "Hide the sidebar" }).ClickAsync();
        await Assertions.Expect(app.Page.Locator(".sidebar")).ToBeHiddenAsync();
        await app.ReloadAsync();
        await app.Page.Locator(".shell").WaitForAsync();
        await Assertions.Expect(app.Page.Locator(".sidebar")).ToBeHiddenAsync();
        await app.Page.GetByRole(AriaRole.Button, new() { Name = "Show the sidebar" }).ClickAsync();
        await Assertions.Expect(app.Page.Locator(".sidebar")).ToBeVisibleAsync();
        app.AssertClean();
    }

    [Theory]
    [InlineData("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/150.0.0.0 Safari/537.36", true)]
    [InlineData("Mozilla/5.0 (Linux; Android 10; K) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/150.0.0.0 Mobile Safari/537.36", false)]
    public async Task The_windows_app_is_offered_on_windows_only(string browser, bool offered)
    {
        await using var app = await AppRig.OpenAsync(site);
        await app.Context.AddInitScriptAsync($"Object.defineProperty(Navigator.prototype, 'userAgent', {{ get: () => '{browser}' }});");
        await app.ReloadAsync();
        await Assertions.Expect(app.Page.Locator("#composer")).ToBeVisibleAsync();
        await Assertions.Expect(app.Page.Locator("#windows-app")).ToHaveCountAsync(offered ? 1 : 0);
        if (offered) await Assertions.Expect(app.Page.Locator("#windows-app")).ToHaveAttributeAsync("href", "https://github.com/LostBeard/BrainSpawn/releases/latest/download/BrainSpawn-win-Setup.exe");
        await app.ShotAsync(offered ? "home-windows" : "home-other");
        app.AssertClean();
    }

    [Fact]
    public async Task Back_returns_to_the_previous_page()
    {
        await using var app = await AppRig.OpenAsync(site, "settings");
        await app.Page.Locator(".sidebar .item[href='#/hive']").ClickAsync();
        await Assertions.Expect(app.Page.Locator("main h1")).ToHaveTextAsync("Hive");
        await app.Page.GoBackAsync();
        await Assertions.Expect(app.Page.Locator("main h1")).ToHaveTextAsync("Settings");
        app.AssertClean();
    }

    /// <summary>On a phone a button that was tapped looks as if the mouse were still on it.</summary>
    [Theory]
    [InlineData(ColorScheme.Light)]
    [InlineData(ColorScheme.Dark)]
    public async Task A_button_can_be_read_with_the_mouse_on_it(ColorScheme scheme)
    {
        await using var app = await AppRig.OpenAsync(site, "tools", scheme, 1280, 860, false);
        var button = app.Page.Locator("#add-server");
        var before = await ColorAsync();
        await button.HoverAsync();
        await Task.Delay(400); // it may change slowly
        Assert.Equal(before, await ColorAsync());

        Task<string> ColorAsync() => button.EvaluateAsync<string>("b => { const s = getComputedStyle(b); return s.backgroundColor + ' under ' + s.color; }");
    }
}

static class Contrast
{
    /// <summary>Every visible text that is under WCAG AA's 4.5 : 1 (3 : 1 for large text) against the background behind it.</summary>
    public const string Script = """
        () => {
            const parse = c => { const m = c.match(/[\d.]+/g).map(Number); return { r: m[0], g: m[1], b: m[2], a: m.length > 3 ? m[3] : 1 }; };
            const lum = c => { const f = v => { v /= 255; return v <= .03928 ? v / 12.92 : ((v + .055) / 1.055) ** 2.4; }; return .2126 * f(c.r) + .7152 * f(c.g) + .0722 * f(c.b); };
            const back = e => { for (; e; e = e.parentElement) { const c = parse(getComputedStyle(e).backgroundColor); if (c.a === 1) return c; } return { r: 255, g: 255, b: 255 }; };
            const bad = [];
            for (const e of document.querySelectorAll('.shell *')) {
                const text = [...e.childNodes].filter(n => n.nodeType === 3).map(n => n.data.trim()).join(' ').trim();
                if (!text || !e.checkVisibility({ visibilityProperty: true })) continue;
                const s = getComputedStyle(e), a = lum(parse(s.color)), b = lum(back(e));
                const ratio = (Math.max(a, b) + .05) / (Math.min(a, b) + .05), size = parseFloat(s.fontSize);
                if (ratio < (size >= 24 || (size >= 18.66 && +s.fontWeight >= 700) ? 3 : 4.5)) bad.push(`"${text.slice(0, 40)}" has contrast ${ratio.toFixed(2)}`);
            }
            return bad;
        }
        """;
}
