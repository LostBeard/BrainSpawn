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

        await app.Page.ReloadAsync();
        await app.Page.GetByRole(AriaRole.Button, new() { Name = "System", Exact = true }).ClickAsync();
        await Body(app).ToHaveCSSAsync("background-color", system == ColorScheme.Dark ? Dark : Light);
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
