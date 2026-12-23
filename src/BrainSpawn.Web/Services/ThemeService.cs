using SpawnDev.SpawnJS;
using SpawnDev.SpawnJS.JSObjects;

namespace BrainSpawn.Web.Services;

public enum ThemeChoice { System, Light, Dark }

/// <summary>
/// The theme. System is the stylesheet's own behaviour (light only when the browser says light, dark otherwise). A fixed choice is the
/// data-theme attribute on the root element, which index.html also sets before the first paint.
/// </summary>
public sealed class ThemeService(SpawnJSRuntime js, LocalStore store)
{
    const string Key = "brainspawn.theme";

    public ThemeChoice Choice { get; private set; } = store.Get(Key) switch { "light" => ThemeChoice.Light, "dark" => ThemeChoice.Dark, _ => ThemeChoice.System };

    public void Set(ThemeChoice choice)
    {
        Choice = choice;
        var value = choice switch { ThemeChoice.Light => "light", ThemeChoice.Dark => "dark", _ => null };
        store.Set(Key, value);
        using var document = js.Get<Document>("document");
        using var root = document.DocumentElement!;
        if (value is null) root.RemoveAttribute("data-theme"); else root.SetAttribute("data-theme", value);
    }
}
