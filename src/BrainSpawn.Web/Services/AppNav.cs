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
    public static readonly AppPage Models = new("models", "Models", "models");
    public static readonly AppPage Create = new("create", "Create", "image");
    public static readonly AppPage Train = new("train", "Train", "flask");
    public static readonly AppPage Library = new("library", "Library", "library");
    public static readonly AppPage Hive = new("hive", "Hive", "hive");
    public static readonly AppPage Device = new("device", "Device check", "device");
    public static readonly AppPage Activity = new("activity", "Activity", "pulse");
    public static readonly AppPage Settings = new("settings", "Settings", "gear");

    public static readonly IReadOnlyList<AppPage> Main = [Chat, Assistants, Models, Create, Train, Library, Hive];
    static readonly IReadOnlyList<AppPage> All = [.. Main, Activity, Device, Settings];

    /// <summary>What a page cannot know in a browser, it does not offer there.</summary>
    public static IReadOnlyList<AppPage> Bottom(bool desktop) => desktop ? [Activity, Device, Settings] : [Device, Settings];

    readonly Window _window;

    public AppNav(SpawnJSRuntime js)
    {
        _window = js.Get<Window>("window");
        Current = Read();
        _window.OnHashChange += OnHashChange;
    }

    public AppPage Current { get; private set; }

    public event Action? Changed;

    void OnHashChange(HashChangeEvent e)
    {
        Current = Read();
        Changed?.Invoke();
    }

    public void Go(AppPage page)
    {
        using var location = _window.Location;
        location.JSRef!.Set("hash", "#/" + page.Path);
    }

    AppPage Read()
    {
        using var location = _window.Location;
        var path = location.Hash.TrimStart('#').Trim('/');
        return All.FirstOrDefault(p => string.Equals(p.Path, path, StringComparison.OrdinalIgnoreCase)) ?? Chat;
    }

    public void Dispose()
    {
        _window.OnHashChange -= OnHashChange;
        _window.Dispose();
    }
}
