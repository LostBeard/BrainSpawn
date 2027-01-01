using System.Text.RegularExpressions;
using Microsoft.Playwright;

namespace BrainSpawn.Web.Tests;

public class ThemeTests(Site site) : IClassFixture<Site>
{
    const string Dark = "rgb(23, 23, 26)", Light = "rgb(255, 255, 255)";

    static ILocatorAssertions Body(AppRig app) => Assertions.Expect(app.Page.Locator("body"));

    [Fact]
    public async Task System_follows_the_device_while_the_app_is_open()
    {
        await using var app = await AppRig.OpenAsync(site, "settings", ColorScheme.Light);
        await Body(app).ToHaveCSSAsync("background-color", Light);
        await app.Page.EmulateMediaAsync(new PageEmulateMediaOptions { ColorScheme = ColorScheme.Dark });
        await Body(app).ToHaveCSSAsync("background-color", Dark);
        app.AssertClean();
    }

    [Theory]
    [InlineData("Light", ColorScheme.Dark, Light)]
    [InlineData("Dark", ColorScheme.Light, Dark)]
    public async Task A_fixed_choice_beats_the_system_and_is_there_before_the_app_starts(string choice, ColorScheme system, string expected)
    {
        await using var app = await AppRig.OpenAsync(site, "settings", system);
        await app.Page.GetByRole(AriaRole.Button, new() { Name = choice, Exact = true }).ClickAsync();
        await Body(app).ToHaveCSSAsync("background-color", expected);
        app.AssertClean();

        // Without the app's script only index.html and the stylesheet are left: what is painted while .NET loads.
        await app.Page.RouteAsync("**/main.classic.js", r => r.AbortAsync());
        await app.Page.ReloadAsync();
        await Assertions.Expect(app.Page.Locator(".boot")).ToBeVisibleAsync();
        await Body(app).ToHaveCSSAsync("background-color", expected);
        await app.Page.UnrouteAsync("**/main.classic.js");

        await app.ReloadAsync();
        await app.Page.GetByRole(AriaRole.Button, new() { Name = "System", Exact = true }).ClickAsync();
        await Body(app).ToHaveCSSAsync("background-color", system == ColorScheme.Dark ? Dark : Light);
    }

    static double Contrast(string one, string other)
    {
        static double Light(string colour)
        {
            var c = Regex.Matches(colour, @"\d+").Take(3).Select(m => int.Parse(m.Value) / 255.0).Select(v => v <= .04045 ? v / 12.92 : Math.Pow((v + .055) / 1.055, 2.4)).ToArray();
            return .2126 * c[0] + .7152 * c[1] + .0722 * c[2];
        }
        var (a, b) = (Light(one), Light(other));
        return (Math.Max(a, b) + .05) / (Math.Min(a, b) + .05);
    }

    [Theory]
    [InlineData(ColorScheme.Dark)]
    [InlineData(ColorScheme.Light)]
    public async Task Every_color_can_be_read_and_is_there_before_the_app_starts(ColorScheme system)
    {
        await using var app = await AppRig.OpenAsync(site, "settings", system);
        var choices = app.Page.Locator(".accents button");
        await Assertions.Expect(choices).ToHaveCountAsync(6);
        var seen = new HashSet<string>();
        for (var i = 5; i >= 0; i--)
        {
            await choices.Nth(i).ClickAsync();
            await Assertions.Expect(choices.Nth(i)).ToHaveAttributeAsync("aria-pressed", "true");
            var now = await app.Page.EvaluateAsync<string[]>("""
                () => {
                    const e = document.body.appendChild(document.createElement('i')), of = (what, value) => { e.style.transition = 'none'; e.style.color = value; return getComputedStyle(e).color; };
                    const all = ['--accent', '--accent-fg', '--link', '--card', '--bg'].map(v => of('color', `var(${v})`));
                    e.remove();
                    return all;
                }
                """);
            var (accent, on, link, card, back) = (now[0], now[1], now[2], now[3], now[4]);
            Assert.True(Contrast(accent, on) >= 4.5 && Contrast(accent, card) >= 3 && Contrast(link, card) >= 4.5 && Contrast(link, back) >= 4.5, $"{i}: {string.Join(' ', now)}");
            seen.Add(accent);
            if (i == 2) await app.ShotAsync("accent-green-" + system);
            if (i != 1) continue;
            await app.Page.RouteAsync("**/main.classic.js", r => r.AbortAsync()); // what is painted while .NET loads
            await app.Page.ReloadAsync();
            await Assertions.Expect(app.Page.Locator("html")).ToHaveAttributeAsync("data-accent", "blue");
            await app.Page.UnrouteAsync("**/main.classic.js");
            await app.ReloadAsync();
            await Assertions.Expect(choices.Nth(1)).ToHaveAttributeAsync("aria-pressed", "true");
        }
        Assert.Equal(6, seen.Count);
        Assert.Null(await app.Page.EvaluateAsync<string?>("localStorage.getItem('brainspawn.accent')")); // violet is the usual one
    }

    [Fact]
    public async Task The_two_copies_of_the_light_colours_are_equal()
    {
        using var http = new HttpClient();
        var css = await http.GetStringAsync(site.Url + "css/app.css");
        var blocks = Regex.Matches(css, @"color-scheme: light;(?<body>[^}]*)\}").Select(m => Regex.Replace(m.Groups["body"].Value, @"\s+", " ").Trim()).ToList();
        Assert.Equal(2, blocks.Count);
        Assert.Equal(blocks[0], blocks[1]);
    }
}
