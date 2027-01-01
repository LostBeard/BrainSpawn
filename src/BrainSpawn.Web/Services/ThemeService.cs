using SpawnDev.SpawnJS;
using SpawnDev.SpawnJS.JSObjects;

namespace BrainSpawn.Web.Services;

public enum ThemeChoice { System, Light, Dark }

/// <summary>The colour of buttons, links and switches. The stylesheet has the values, a pair for light and one for dark.</summary>
public enum AccentChoice { Violet, Blue, Green, Orange, Pink, Gray }

/// <summary>
/// The theme. System is the stylesheet's own behaviour (light only when the browser says light, dark otherwise). A fixed choice is the
/// data-theme attribute on the root element, which index.html also sets before the first paint.
/// </summary>
public sealed class ThemeService(SpawnJSRuntime js, LocalStore store)
{
    const string Key = "brainspawn.theme", AccentKey = "brainspawn.accent";

    public ThemeChoice Choice { get; private set; } = store.Get(Key) switch { "light" => ThemeChoice.Light, "dark" => ThemeChoice.Dark, _ => ThemeChoice.System };

    public void Set(ThemeChoice choice)
    {
        Choice = choice;
        var value = choice switch { ThemeChoice.Light => "light", ThemeChoice.Dark => "dark", _ => null };
        store.Set(Key, value);
        Mark("data-theme", value);
    }

    public AccentChoice Accent { get; private set; } = Enum.TryParse<AccentChoice>(store.Get(AccentKey), true, out var saved) && Enum.IsDefined(saved) ? saved : AccentChoice.Violet;

    public void Set(AccentChoice accent)
    {
        Accent = accent;
        var value = accent == AccentChoice.Violet ? null : accent.ToString().ToLowerInvariant();
        store.Set(AccentKey, value);
        Mark("data-accent", value);
    }

    void Mark(string attribute, string? value)
    {
        using var document = js.Get<Document>("document");
        using var root = document.DocumentElement!;
        if (value is null) root.RemoveAttribute(attribute); else root.SetAttribute(attribute, value);
    }
}
