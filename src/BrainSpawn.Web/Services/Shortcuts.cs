using SpawnDev.SpawnJS;
using SpawnDev.SpawnJS.JSObjects;

namespace BrainSpawn.Web.Services;

public enum Shortcut { Search, NewChat, Sidebar, Settings }

/// <summary>The keys that work everywhere in the app: Ctrl, or Command on a Mac, with one more.</summary>
public sealed class Shortcuts : IDisposable
{
    static bool _mac;
    readonly Document _document;

    public Shortcuts(SpawnJSRuntime js)
    {
        _mac = js.Get<string?>("navigator.platform")?.StartsWith("Mac", StringComparison.Ordinal) == true;
        _document = js.Get<Document>("document");
        _document.OnKeyDown += OnKeyDown;
    }

    public event Action<Shortcut>? Pressed;

    /// <summary>As it is written on this computer's keyboard.</summary>
    public static string Shown(string keys) => _mac ? $"⌘ {keys.Replace("Shift+", "⇧ ")}" : $"Ctrl+{keys}";

    /// <summary>Whoever works with the keyboard goes on writing at once. A phone would only open its keyboard, so a tap does not lead here.</summary>
    public async Task FocusAsync(string id)
    {
        // The page may have to be drawn first, which takes seconds on a slow device, and as long as a dialog is open nothing behind it can be focused. So it is done when it has worked.
        for (var i = 0; i < 200; i++)
        {
            await Task.Delay(50);
            using var active = _document.ActiveElement;
            if (active?.Id == id) return;
            using var element = _document.GetElementById<HTMLElement>(id);
            element?.Focus();
        }
    }

    void OnKeyDown(KeyboardEvent e)
    {
        if (!(_mac ? e.MetaKey : e.CtrlKey) || e.AltKey || e.Repeat || Pressed is null) return;
        Shortcut? pressed = (e.Key?.ToLowerInvariant(), e.ShiftKey) switch
        {
            ("k", false) => Shortcut.Search,
            ("o", true) => Shortcut.NewChat,
            ("b", false) => Shortcut.Sidebar,
            (",", false) => Shortcut.Settings,
            _ => null,
        };
        if (pressed is not { } shortcut) return;
        e.PreventDefault(); // browsers have their own use for most of them
        Pressed.Invoke(shortcut);
    }

    public void Dispose()
    {
        _document.OnKeyDown -= OnKeyDown;
        _document.Dispose();
    }
}
