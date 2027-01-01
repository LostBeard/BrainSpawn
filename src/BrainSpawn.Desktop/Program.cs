using BrainSpawn.Desktop;
using BrainSpawn.Server;
using Velopack;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        if (args is [BrainSpawn.Brain.CodeProcess.Argument]) return BrainSpawn.Brain.CodeProcess.Serve(Console.OpenStandardInput(), Console.OpenStandardOutput()); // a program that a model has written, in this process and nowhere else

        // First, always: during an install, update or uninstall Velopack starts this program for a moment, and Run() then ends it.
        var velopack = VelopackApp.Build().SetArgs(args);
        if (OperatingSystem.IsWindows()) velopack.OnBeforeUninstallFastCallback(_ => Autostart.Enabled = false);
        velopack.Run();

        if (args.FirstOrDefault(a => a.StartsWith("--after=", StringComparison.Ordinal)) is { } after && int.TryParse(after[8..], out var before)) WaitFor(before);
        var data = new DataFolder();
        DesktopLog.Open(data.Path);
        try
        {
            using var instance = SingleInstance.Take(data.Path, quit: args.Contains("--quit"));
            if (instance is null) return 0; // the one that is running shows its window, or quits
            using var app = new DesktopApp(data, instance);
            app.Run(openWindow: !args.Contains("--tray"));
            return 0;
        }
        catch (Exception ex)
        {
            DesktopLog.Write("fatal: " + ex);
            return 1;
        }
    }

    /// <summary>The BrainSpawn that has started this one ends first: two of them do not get along.</summary>
    static void WaitFor(int process)
    {
        try
        {
            using var other = System.Diagnostics.Process.GetProcessById(process);
            other.WaitForExit(30_000);
        }
        catch (ArgumentException) { } // it has ended already
    }
}
