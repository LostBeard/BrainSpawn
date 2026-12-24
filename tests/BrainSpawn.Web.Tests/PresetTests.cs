using Microsoft.Playwright;

namespace BrainSpawn.Web.Tests;

/// <summary>Chat settings that are kept under a name.</summary>
public class PresetTests(Site site) : IClassFixture<Site>
{
    [Fact]
    public async Task Settings_are_kept_under_a_name_and_come_back()
    {
        await using var app = await AppRig.OpenAsync(site, "", ColorScheme.Dark, 1280, 860, false);
        var page = app.Page;
        var (preset, name, save, instructions) = (page.Locator("#preset"), page.Locator("#preset-name"), page.Locator("#preset-save"), page.Locator("#instructions"));
        Task ShowsAsync(string text) => Assertions.Expect(preset.Locator("option:checked")).ToHaveTextAsync(text);
        Task ChooseAsync(string label) => preset.SelectOptionAsync(new SelectOptionValue { Label = label });

        await page.Locator("#chat-settings-button").ClickAsync();
        await ShowsAsync("The defaults");
        await Assertions.Expect(save).ToHaveCountAsync(0); // nothing to keep
        await page.Locator("#temperature").FillAsync("0.2");
        await instructions.FillAsync("Answer like a teacher.");
        await ShowsAsync("Not saved");
        await Assertions.Expect(save).ToBeDisabledAsync();
        await name.FillAsync("  Teacher <b> ");
        await app.ShotAsync("preset-name");
        await save.ClickAsync();
        await ShowsAsync("Teacher <b>");
        await ChooseAsync("The defaults");
        await Assertions.Expect(instructions).ToHaveValueAsync("");
        await page.Locator("#temperature").FillAsync("1.4");
        await name.FillAsync("Bard");
        await save.ClickAsync();
        await Assertions.Expect(preset.Locator("option")).ToHaveTextAsync(["The defaults", "Bard", "Teacher <b>"]);

        await page.ReloadAsync();
        await page.Locator("#chat-settings-button").ClickAsync();
        await ShowsAsync("Bard");
        await ChooseAsync("Teacher <b>");
        await Assertions.Expect(instructions).ToHaveValueAsync("Answer like a teacher.");
        await Assertions.Expect(page.Locator("#temperature")).ToHaveValueAsync("0.2");
        await app.ShotAsync("preset");

        // Changed: the name is still there, to replace it.
        await instructions.FillAsync("Answer like a strict teacher.");
        await ShowsAsync("Not saved");
        await Assertions.Expect(name).ToHaveValueAsync("Teacher <b>");
        await Assertions.Expect(save).ToHaveTextAsync("Replace");
        await save.ClickAsync();
        await ChooseAsync("Bard");
        await ChooseAsync("Teacher <b>");
        await Assertions.Expect(instructions).ToHaveValueAsync("Answer like a strict teacher.");

        await page.Locator("#preset-delete").ClickAsync();
        await ShowsAsync("Not saved"); // the settings stay as they are
        await Assertions.Expect(instructions).ToHaveValueAsync("Answer like a strict teacher.");
        await Assertions.Expect(preset.Locator("option")).ToHaveTextAsync(["Not saved", "The defaults", "Bard"]);
        app.AssertClean();
    }

    [Fact]
    public async Task Presets_that_cannot_be_read_do_no_harm()
    {
        await using var app = await AppRig.OpenAsync(site, "", ColorScheme.Dark, 1280, 860, false);
        foreach (var broken in new[] { "{", "[null]", """[{"name":"No settings"},{"name":"Wild","choices":{"temperature":99}}]""" })
        {
            await app.Page.EvaluateAsync("text => localStorage.setItem('brainspawn.chat.presets', text)", broken);
            await app.Page.ReloadAsync();
            await app.Page.Locator("#chat-settings-button").ClickAsync();
            await Assertions.Expect(app.Page.Locator("#preset option")).ToHaveTextAsync(broken.Contains("Wild") ? ["The defaults", "Wild"] : ["The defaults"]);
        }
        await app.Page.Locator("#preset").SelectOptionAsync("Wild");
        await Assertions.Expect(app.Page.Locator("#temperature")).ToHaveValueAsync("1.5"); // as far as the slider goes
        app.AssertClean();
    }

    [Fact]
    public async Task On_a_phone_the_name_fits_beside_its_button()
    {
        await using var app = await AppRig.OpenAsync(site, "", ColorScheme.Light, 360, 640, true);
        await app.Page.Locator("#chat-settings-button").ClickAsync();
        await app.Page.Locator("#instructions").FillAsync("Answer like a teacher.");
        await app.Page.Locator("#preset-name").FillAsync("A teacher with a rather long name, of 40");
        await app.ShotAsync("preset-phone");
        Assert.True(await app.Page.EvaluateAsync<bool>("document.querySelector('#chat-settings').scrollWidth <= document.querySelector('#chat-settings').clientWidth"), "The card scrolls sideways.");
    }
}
