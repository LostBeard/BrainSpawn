namespace BrainSpawn.Server.Tests;

/// <summary>A test with the page that the app's window shows, in Chromium. It needs the web app in artifacts/web (tools/build-desktop.sh), and no model.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class WindowFactAttribute : FactAttribute
{
    public WindowFactAttribute()
    {
        if (!File.Exists(Path.Combine(Web, "index.html"))) Skip = "No web app in artifacts/web. Run tools/build-desktop.sh";
        else if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") is not null) Skip = "Chromium is not installed where releases are built.";
    }

    public static string Web
    {
        get
        {
            var folder = new DirectoryInfo(AppContext.BaseDirectory);
            while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "BrainSpawn.slnx"))) folder = folder.Parent;
            return Path.Combine(folder?.FullName ?? "", "artifacts", "web", "wwwroot");
        }
    }
}
