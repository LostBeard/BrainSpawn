using Microsoft.Playwright;

namespace BrainSpawn.Web.Tests;

public class LookTests(Site site) : IClassFixture<Site>
{
    static readonly string[] Routes = ["", "projects", "assistants", "characters", "skills", "models", "create", "translate", "transcribe", "train", "recipes", "library", "hive", "device", "settings"];

    /// <summary>Texts, buttons and fields that lie on each other, in the page and in the sidebar.</summary>
    const string Overlap = """
        () => {
            const all = [...document.querySelectorAll('main *, .sidebar *')].filter(e => (e.matches('button, a, input, select, textarea') || [...e.childNodes].some(n => n.nodeType === 3 && n.data.trim())) && e.checkVisibility({ opacityProperty: true, visibilityProperty: true }) && getComputedStyle(e).position !== 'absolute');
            const boxes = all.map(e => ({ e, r: e.getBoundingClientRect() })).filter(b => b.r.width > 2 && b.r.height > 2), found = [];
            const fixed = e => { for (; e; e = e.parentElement) if (/fixed|sticky|absolute/.test(getComputedStyle(e).position)) return e; return null; };
            for (let i = 0; i < boxes.length; i++) for (let j = i + 1; j < boxes.length; j++) {
                const [a, b] = [boxes[i], boxes[j]];
                if (a.e.contains(b.e) || b.e.contains(a.e) || fixed(a.e) !== fixed(b.e)) continue;
                const w = Math.min(a.r.right, b.r.right) - Math.max(a.r.left, b.r.left), h = Math.min(a.r.bottom, b.r.bottom) - Math.max(a.r.top, b.r.top);
                if (w > 3 && h > 3) found.push(`"${(a.e.innerText || a.e.id || a.e.tagName).trim().slice(0, 40)}" and "${(b.e.innerText || b.e.id || b.e.tagName).trim().slice(0, 40)}" overlap by ${Math.round(w)} x ${Math.round(h)}`);
            }
            return found.slice(0, 8);
        }
        """;

    [Theory]
    [InlineData(ColorScheme.Dark, "desktop", 1280, 860)]
    [InlineData(ColorScheme.Light, "desktop", 1280, 860)]
    [InlineData(ColorScheme.Dark, "wide", 1920, 1000)] // two columns
    [InlineData(ColorScheme.Dark, "small", 1010, 650)] // the window in which TJ saw things overlap (2026-12-27)
    [InlineData(ColorScheme.Dark, "phone", 390, 780)]
    [InlineData(ColorScheme.Light, "phone", 390, 780)]
    [InlineData(ColorScheme.Light, "narrow", 320, 640)] // the narrowest phones, and a sign for wider fonts: on Linux, Translate was wider than a phone
    public async Task Every_page_opens_from_the_menu_fits_and_is_readable(ColorScheme scheme, string size, int width, int height)
    {
        var phone = size is "phone" or "narrow";
        var label = $"{size}-{scheme.ToString().ToLowerInvariant()}";
        await using var app = await AppRig.OpenAsync(site, scheme: scheme, width: width, height: height, phone: phone);
        if (size == "narrow") await app.Page.AddStyleTagAsync(new() { Content = "body { font-family: Verdana, 'DejaVu Sans', sans-serif }" }); // as wide as what Linux and some phones have
        var wrong = new List<string>();
        foreach (var route in Routes)
        {
            if (phone)
            {
                await app.Page.GetByRole(AriaRole.Button, new() { Name = "Open the menu" }).ClickAsync();
                await app.Page.WaitForTimeoutAsync(250);
                if (route == "") await app.ShotAsync($"{label}-menu");
            }
            if (await app.Page.Locator($".sidebar .item[href='#/{route}']").CountAsync() == 0)
            {
                await app.Page.Locator("#more").ClickAsync();
                if (route == "characters") await app.ShotAsync($"{label}-more");
            }
            await app.Page.Locator($".sidebar .item[href='#/{route}']").ClickAsync();
            await Assertions.Expect(app.Page.Locator(".sidebar .item.active")).ToHaveAttributeAsync("href", "#/" + route);
            await Assertions.Expect(app.Page.Locator("main h1")).ToBeVisibleAsync();
            if (phone) await Assertions.Expect(app.Page.Locator(".sidebar")).ToBeHiddenAsync();
            var overflow = await app.Page.EvaluateAsync<int>("Math.max(...[document.documentElement, document.querySelector('main')].map(e => e.scrollWidth - e.clientWidth))");
            if (overflow > 0) wrong.Add($"{route}: {overflow}px too wide");
            var longer = await app.Page.EvaluateAsync<int>("document.documentElement.scrollHeight - document.documentElement.clientHeight"); // only what is in it rolls, or there are two scrollbars
            if (longer > 0) wrong.Add($"{route}: the window itself is {longer}px too long");
            wrong.AddRange((await app.Page.EvaluateAsync<string[]>("[...document.querySelectorAll('.card > .note + .actions')].filter(a => a.getBoundingClientRect().top - a.previousElementSibling.getBoundingClientRect().bottom < 8).map(a => a.innerText.trim())")).Select(b => $"{route}: the button '{b}' touches the text above it"));
            wrong.AddRange((await app.Page.EvaluateAsync<string[]>(Contrast.Script)).Select(p => $"{(route == "" ? "home" : route)}: {p}"));
            wrong.AddRange((await app.Page.EvaluateAsync<string[]>(Overlap)).Select(p => $"{(route == "" ? "home" : route)}: {p}"));
            try { await app.ShotAsync($"{label}-{(route == "" ? "home" : route)}"); }
            catch (Xunit.Sdk.XunitException e) { wrong.Add(e.Message); } // all pages are told at once
        }
        Assert.True(wrong.Count == 0, string.Join('\n', wrong));
        app.AssertClean();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_user_chooses_what_stays_in_the_sidebar(bool phone)
    {
        await using var app = await AppRig.OpenAsync(site, scheme: phone ? ColorScheme.Light : ColorScheme.Dark, width: phone ? 360 : 1280, height: phone ? 740 : 651, phone: phone);
        var page = app.Page;
        ILocator Entry(string to) => page.Locator($".sidebar .item[href='#/{to}']");
        async Task MenuAsync() { if (phone) await page.GetByRole(AriaRole.Button, new() { Name = "Open the menu" }).ClickAsync(); }

        await MenuAsync();
        await Assertions.Expect(Entry("models")).ToBeVisibleAsync();
        await Assertions.Expect(Entry("skills")).ToHaveCountAsync(0);
        await page.Locator("#more").ClickAsync();
        await Assertions.Expect(Entry("skills")).ToBeInViewportAsync(new() { Ratio = 1 });
        if (!phone)
        {
            await page.SetViewportSizeAsync(1280, 860);
            var (more, pages) = (await page.Locator("#more").BoundingBoxAsync(), await page.Locator("#more-pages").BoundingBoxAsync());
            Assert.InRange(pages!.Y - more!.Y, -12, 12); // beside it
            Assert.True(pages.X >= more.X + more.Width, "It covers the sidebar.");
            await page.SetViewportSizeAsync(1280, 651);
        }
        await page.Keyboard.PressAsync("Escape");
        await Assertions.Expect(Entry("skills")).ToHaveCountAsync(0);

        await page.Locator("#more").ClickAsync();
        await page.Locator("#more-edit").ClickAsync();
        await app.ShotAsync("sidebar-edit-" + (phone ? "phone" : "desktop"));
        await page.Locator("#more-pages label", new() { HasText = "Skills" }).ClickAsync();
        await page.Locator("#more-pages label", new() { HasText = "Models" }).ClickAsync();
        await page.Locator("#more-done").ScrollIntoViewIfNeededAsync();
        await page.Locator("#more-done").ClickAsync();
        await Assertions.Expect(page.Locator("#more-pages")).ToHaveCountAsync(0);
        await Assertions.Expect(Entry("skills")).ToBeVisibleAsync();
        await Assertions.Expect(Entry("models")).ToHaveCountAsync(0);

        await app.ReloadAsync();
        await MenuAsync();
        await Assertions.Expect(Entry("skills")).ToBeVisibleAsync();
        await page.Locator("#more").ClickAsync();
        await Entry("models").ClickAsync();
        await Assertions.Expect(page.Locator("main h1")).ToHaveTextAsync("Models");
        await Assertions.Expect(page.Locator("#more-pages")).ToHaveCountAsync(0);
        await MenuAsync();
        await Assertions.Expect(page.Locator(".sidebar .item.active")).ToHaveTextAsync("Models"); // as long as it is open, it is there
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

    /// <summary>An iPhone 17 showed "Qwen3 0.(" once the button for research stood in the same row.</summary>
    [Fact]
    public async Task The_models_name_has_room_on_a_phone()
    {
        await using var app = await AppRig.OpenAsync(site, "", ColorScheme.Light, 390, 780, true);
        var model = app.Page.Locator("#model");
        await model.SelectOptionAsync("qwen3:0.6b-q8_0");
        await Assertions.Expect(app.Page.Locator("#think")).ToBeVisibleAsync();
        await Assertions.Expect(app.Page.Locator("#research")).ToBeVisibleAsync();
        await app.ShotAsync("phone-model-name");
        var (has, needs) = (await model.EvaluateAsync<double>("m => m.clientWidth - 8"), await model.EvaluateAsync<double>("m => { const c = document.createElement('canvas').getContext('2d'); c.font = getComputedStyle(m).font; return c.measureText(m.selectedOptions[0].text).width + 18; }")); // 18: the arrow
        Assert.True(has >= needs, $"{has:0} pixels for a name that needs {needs:0}");
        Assert.True(await app.Page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= innerWidth"));
    }

    /// <summary>The report says which BrainSpawn it is about, and nothing leaves the page before the user clicks.</summary>
    [Fact]
    public async Task A_problem_can_be_reported_from_the_settings()
    {
        await using var app = await AppRig.OpenAsync(site, "settings");
        var link = app.Page.Locator("#report-problem");
        await Assertions.Expect(link).ToBeVisibleAsync();
        var address = new Uri((await link.GetAttributeAsync("href"))!);
        Assert.Equal("https://github.com/LostBeard/BrainSpawn/issues/new", address.GetLeftPart(UriPartial.Path));
        var body = Uri.UnescapeDataString(address.Query["?body=".Length..]);
        Assert.Contains("**Which device, graphics card and model?**", body);
        Assert.EndsWith($"BrainSpawn {await app.Page.Locator("#build").InnerTextAsync()}, website", body);
        await link.ScrollIntoViewIfNeededAsync();
        await app.ShotAsync("settings-report");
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
