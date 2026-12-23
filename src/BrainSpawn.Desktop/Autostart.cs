using Microsoft.Win32;

namespace BrainSpawn.Desktop;

/// <summary>Start with Windows: this user's Run entry, which needs no admin rights and shows in Task Manager's Startup list.</summary>
static class Autostart
{
    const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run", Name = "BrainSpawn";

    static string Command => $"\"{Environment.ProcessPath}\" --tray";

    public static bool Enabled
    {
        get
        {
            if (!OperatingSystem.IsWindows()) return false;
            using var key = Registry.CurrentUser.OpenSubKey(Key);
            return key?.GetValue(Name) is not null;
        }
        set
        {
            if (!OperatingSystem.IsWindows()) return;
            using var key = Registry.CurrentUser.CreateSubKey(Key);
            if (value) key.SetValue(Name, Command); else key.DeleteValue(Name, throwOnMissingValue: false);
        }
    }
}
