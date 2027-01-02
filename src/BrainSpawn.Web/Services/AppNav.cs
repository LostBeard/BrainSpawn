using SpawnDev.SpawnJS;
using SpawnDev.SpawnJS.JSObjects;

namespace BrainSpawn.Web.Services;

/// <summary>A page of the app.</summary>
/// <param name="Path">The part after "#/". Empty for the home page.</param>
public sealed record AppPage(string Path, string Title, string Icon);

/// <summary>
/// Which page is shown. The address is "#/models": it works the same on GitHub Pages, on any other static host and in the desktop window,
/// with no server rule for deep links.
/// </summary>
public sealed class AppNav : IDisposable
{
    public static readonly AppPage Chat = new("", "New chat", "chat");
    public static readonly AppPage Assistants = new("assistants", "Assistants", "person");
    public static readonly AppPage Characters = new("characters", "Characters", "mask");
    public static readonly AppPage Projects = new("projects", "Projects", "folder");
    public static readonly AppPage Skills = new("skills", "Skills", "book");
    /// <summary>In the desktop app only.</summary>
    public static readonly AppPage Scheduled = new("scheduled", "Scheduled", "calendar");
    public static readonly AppPage Models = new("models", "Models", "models");
    public static readonly AppPage Create = new("create", "Create", "image");
    public static readonly AppPage Translate = new("translate", "Translate", "globe");
    public static readonly AppPage Transcribe = new("transcribe", "Transcribe", "captions");
    public static readonly AppPage Train = new("train", "Train", "flask");
    public static readonly AppPage Recipes = new("recipes", "Recipes", "steps");
    public static readonly AppPage Library = new("library", "Library", "library");
    public static readonly AppPage Hive = new("hive", "Hive", "hive");
    /// <summary>Where an invitation leads. What follows is the invitation.</summary>
    public static readonly AppPage Join = new("join", "Join a hive", "hive");
    public static readonly AppPage Device = new("device", "Device check", "device");
    public static readonly AppPage Activity = new("activity", "Activity", "pulse");
    public static readonly AppPage Tools = new("tools", "Tools", "plug");
    public static readonly AppPage Settings = new("settings", "Settings", "gear");

    public static readonly IReadOnlyList<AppPage> Main = [Chat, Projects, Assistants, Characters, Skills, Models, Create, Translate, Transcribe, Train, Recipes, Scheduled, Library, Hive];
    static readonly IReadOnlyList<AppPage> All = [.. Main, Join, Tools, Activity, Device, Settings];

    /// <summary>A browser does not offer what it cannot do.</summary>
    public static IEnumerable<AppPage> Here(bool desktop) => Main.Where(p => desktop || p != Scheduled);

    /// <summary>What a page cannot know in a browser, it does not offer there.</summary>
    public static IReadOnlyList<AppPage> Bottom(bool desktop) => desktop ? [Activity, Device, Settings] : [Device, Settings];

    readonly Window _window;

    public AppNav(SpawnJSRuntime js)
    {
        _window = js.Get<Window>("window");
        (Current, Argument) = Read();
        _window.OnHashChange += OnHashChange;
    }

    public AppPage Current { get; private set; }

    /// <summary>What follows the page in the address: "new" in "#/assistants/new". Empty for the page itself.</summary>
    public string Argument { get; private set; }

    public event Action? Changed;

    void OnHashChange(HashChangeEvent e) => Follow();

    void Follow()
    {
        var now = Read();
        if (now == (Current, Argument)) return;
        (Current, Argument) = now;
        Changed?.Invoke();
    }

    /// <summary>The browser reports the new address only later. Whoever goes somewhere is there at once.</summary>
    public void Go(AppPage page, string argument = "")
    {
        using (var location = _window.Location) location.JSRef!.Set("hash", "#/" + page.Path + (argument.Length > 0 ? "/" + argument : ""));
        Follow();
    }

    /// <summary>Goes to what follows "#/" in an address.</summary>
    public void Open(string path)
    {
        using (var location = _window.Location) location.JSRef!.Set("hash", "#/" + path);
        Follow();
    }

    (AppPage, string) Read()
    {
        using var location = _window.Location;
        var parts = location.Hash.TrimStart('#').Trim('/').Split('/', 2);
        return All.FirstOrDefault(p => string.Equals(p.Path, parts[0], StringComparison.OrdinalIgnoreCase)) is { } page ? (page, parts.Length > 1 ? parts[1] : "") : (Chat, "");
    }

    public void Dispose()
    {
        _window.OnHashChange -= OnHashChange;
        _window.Dispose();
    }
}
