namespace BrainSpawn.Server.Tests;

/// <summary>A test with the page that the app's window shows, in Chromium. It needs the web app in artifacts/web (tools/build-desktop.sh), and no model.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class WindowFactAttribute : FactAttribute
{
    public WindowFactAttribute() => Skip = WhyNot;

    /// <summary>Why such a test cannot run here. Null: it can.</summary>
    internal static string? WhyNot => !File.Exists(Path.Combine(Web, "index.html")) ? "No web app in artifacts/web. Run tools/build-desktop.sh"
        : Environment.GetEnvironmentVariable("GITHUB_ACTIONS") is not null ? "Chromium is not installed where releases are built." : null;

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

/// <summary>The same with several cases.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class WindowTheoryAttribute : TheoryAttribute
{
    public WindowTheoryAttribute() => Skip = WindowFactAttribute.WhyNot;
}
