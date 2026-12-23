using System.Diagnostics;
using Microsoft.Playwright;
using Microsoft.Win32;

namespace BrainSpawn.Desktop.Tests;

/// <summary>Runs only where the installers were built (tools/test-update.sh sets the variables), because it installs BrainSpawn for this user.</summary>
public sealed class InstallerFactAttribute : FactAttribute
{
    public InstallerFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("BRAINSPAWN_OLD_SETUP") is null) Skip = "Needs built installers: tools/test-update.sh";
    }
}

public class UpdateTests
{
    [InstallerFact]
    public async Task An_installed_copy_updates_itself_keeps_everything_and_uninstalls_cleanly()
    {
        var setup = Environment.GetEnvironmentVariable("BRAINSPAWN_OLD_SETUP")!;
        var (older, newer) = (Environment.GetEnvironmentVariable("BRAINSPAWN_OLD_VERSION")!, Environment.GetEnvironmentVariable("BRAINSPAWN_NEW_VERSION")!);
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BrainSpawn");
        Assert.False(Directory.Exists(folder), $"BrainSpawn is installed for this user in '{folder}'. The test would replace and remove it, so it does not run.");
        var installed = Path.Combine(folder, "current", "BrainSpawn.exe");
        using var run = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");

        await using var rig = new DesktopRig(installed);
        int Run(string file, params string[] arguments)
        {
            var info = new ProcessStartInfo(file, arguments) { UseShellExecute = false };
            rig.SetEnvironment(info);
            using var process = Process.Start(info)!;
            Assert.True(process.WaitForExit(90_000), $"{Path.GetFileName(file)} did not end.");
            return process.ExitCode;
        }

        try
        {
            Assert.Equal(0, Run(setup, "--silent"));
            Assert.True(File.Exists(installed), "Setup did not install the program.");
            rig.Start();
            var page = await rig.WindowAsync();
            await page.EvaluateAsync("location.hash = '#/settings'");
            await Assertions.Expect(page.Locator("#build")).ToContainTextAsync(older);
            await page.GetByRole(AriaRole.Button, new() { Name = "Light", Exact = true }).ClickAsync();
            await page.Locator("#start-with-windows").CheckAsync();
            await page.Locator("#auto-update").UncheckAsync();

            await page.Locator("#check").ClickAsync();
            await Assertions.Expect(page.Locator("#update-status")).ToContainTextAsync($"Version {newer} is ready", new() { Timeout = 60_000 });
            await page.Locator("#restart").ClickAsync();
            await rig.WindowGoneAsync();

            page = await rig.WindowAsync(); // started again by the updater
            await page.EvaluateAsync("location.hash = '#/settings'");
            await Assertions.Expect(page.Locator("#build")).ToContainTextAsync(newer);
            await Assertions.Expect(page.Locator("html")).ToHaveAttributeAsync("data-theme", "light");
            await Assertions.Expect(page.Locator("#start-with-windows")).ToBeCheckedAsync();
            await Assertions.Expect(page.Locator("#auto-update")).Not.ToBeCheckedAsync();
            await page.Locator("#check").ClickAsync();
            await Assertions.Expect(page.Locator("#update-status")).ToContainTextAsync($"Version {newer} is the newest", new() { Timeout = 30_000 });

            Run(installed, "--quit");
            await rig.WindowGoneAsync();
            await Task.Delay(1500);
            Run(Path.Combine(folder, "Update.exe"), "uninstall", "--silent");
            await DesktopRig.RetryAsync(() => !File.Exists(installed) ? Task.FromResult(true) : throw new InvalidOperationException(), "The program is still there.");
            Assert.Null(run.GetValue("BrainSpawn"));
            Assert.True(File.Exists(Path.Combine(rig.Data, "settings.json")), "The user's data was removed with the program.");
        }
        catch (Exception ex) { throw new InvalidOperationException(ex.Message + "\n" + rig.Log, ex); }
        finally
        {
            if (File.Exists(installed)) { Run(installed, "--quit"); await Task.Delay(2000); Run(Path.Combine(folder, "Update.exe"), "uninstall", "--silent"); }
        }
    }
}
