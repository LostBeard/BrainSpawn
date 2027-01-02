using System.Buffers.Binary;
using System.Text.Json;
using Microsoft.Playwright;

namespace BrainSpawn.Web.Tests;

/// <summary>The website as an app with its own window and icon. What the browser itself says about it counts, and it says nothing when it is satisfied.</summary>
public sealed class InstallTests(Site site) : IClassFixture<Site>
{
    [Fact]
    public async Task The_browser_would_install_it()
    {
        await using var app = await AppRig.OpenAsync(site, "settings");
        var cdp = await app.Context.NewCDPSessionAsync(app.Page);
        var manifest = (await cdp.SendAsync("Page.getAppManifest"))!.Value;
        Assert.EndsWith("/app.webmanifest", manifest.GetProperty("url").GetString());
        Assert.Equal(0, manifest.GetProperty("errors").GetArrayLength());
        // A test's window is a private one, and those install nothing. Any other reason is ours.
        var reasons = (await cdp.SendAsync("Page.getInstallabilityErrors"))!.Value.GetProperty("installabilityErrors").EnumerateArray().Select(e => e.GetProperty("errorId").GetString()).Where(id => id != "in-incognito");
        Assert.Empty(reasons);

        using var told = JsonDocument.Parse(manifest.GetProperty("data").GetString()!);
        var icons = told.RootElement.GetProperty("icons").EnumerateArray().Concat(told.RootElement.GetProperty("shortcuts").EnumerateArray().SelectMany(s => s.GetProperty("icons").EnumerateArray())).ToList();
        foreach (var icon in icons)
        {
            var answer = await app.Context.APIRequest.GetAsync(app.Url + icon.GetProperty("src").GetString());
            Assert.True(answer.Ok, $"{icon.GetProperty("src")}: {answer.Status}");
            var png = await answer.BodyAsync();
            Assert.Equal(icon.GetProperty("sizes").GetString(), $"{BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16))}x{BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20))}");
        }
        foreach (var shortcut in told.RootElement.GetProperty("shortcuts").EnumerateArray())
        {
            await app.Page.GotoAsync(app.Url + shortcut.GetProperty("url").GetString()![2..]);
            await Assertions.Expect(app.Page.Locator("a[aria-current='page']").Filter(new() { HasText = shortcut.GetProperty("name").GetString() }).First).ToBeVisibleAsync();
        }
        app.AssertClean();
    }
}
