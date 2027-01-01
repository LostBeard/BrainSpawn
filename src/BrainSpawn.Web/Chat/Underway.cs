using SpawnDev.SpawnJS;
using SpawnDev.SpawnJS.JSObjects;

namespace BrainSpawn.Web.Chat;

/// <summary>
/// Which chat this tab is answering in. The browser keeps it as long as the tab is there, also when it ends the page for want of memory and starts it again, as Safari does on an iPhone.
/// Without it, the user would find an empty chat then, and would think that the question is lost.
/// </summary>
public static class Underway
{
    const string Key = "brainspawn.answering";

    /// <param name="chat">Null: the answer is there, or has ended in some other way.</param>
    public static void Set(string? chat)
    {
        try
        {
            using var storage = SpawnJSRuntime.Instance.Get<Storage>("sessionStorage");
            if (chat is null) storage.RemoveItem(Key); else storage.SetItem(Key, chat);
        }
        catch (Exception) { } // then the chat is only in the list
    }

    const string AgainKey = "brainspawn.answering.again", OverKey = "brainspawn.answering.over", EngineKey = "brainspawn.engine";
    static int _engine;

    /// <summary>
    /// The name of the engine that all tabs share. Safari keeps a shared engine alive while a page is loaded again, and one that has lost its chip gets no other. So this number is raised then, and all
    /// pages loaded from then on share a new engine.
    /// </summary>
    public static string NameOf(string engine)
    {
        try
        {
            using var storage = SpawnJSRuntime.Instance.Get<Storage>("localStorage");
            _ = int.TryParse(storage.GetItem(EngineKey), out _engine);
        }
        catch (Exception) { } // the first one, then
        return _engine > 0 ? $"{engine} {_engine}" : engine;
    }

    /// <summary>For when the engine has lost its chip: the next page gets a new engine, no matter who loads it. Another tab may have done so already: then its new engine is taken.</summary>
    public static void LeaveEngine()
    {
        try
        {
            using var storage = SpawnJSRuntime.Instance.Get<Storage>("localStorage");
            _ = int.TryParse(storage.GetItem(EngineKey), out var now);
            if (now <= _engine) storage.SetItem(EngineKey, (_engine + 1).ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        catch (Exception) { }
    }

    /// <summary>
    /// The page starts over and asks the last question of this chat again: a browser that has taken the graphics chip away may give a new one only to a new page (WebKit bug 331190).
    /// False when it did so in the last ten minutes: then the user decides, or it could go on for ever.
    /// </summary>
    public static bool StartOver(string chat, bool wished)
    {
        try
        {
            using var storage = SpawnJSRuntime.Instance.Get<Storage>("sessionStorage");
            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (!wished && long.TryParse(storage.GetItem(OverKey), out var last) && now - last < 600) return false;
            storage.SetItem(OverKey, now.ToString(System.Globalization.CultureInfo.InvariantCulture));
            storage.SetItem(AgainKey, chat); // not under the other key: the answer that has just failed still clears that one before the page is gone
        }
        catch (Exception) { if (!wished) return false; } // it could not remember that it has done so
        using var location = SpawnJSRuntime.Instance.WindowThis!.Location;
        location.Reload();
        return true;
    }

    /// <summary>The chat whose last question is to be asked again without the user. It is told once.</summary>
    public static string? TakeAgain()
    {
        try
        {
            using var storage = SpawnJSRuntime.Instance.Get<Storage>("sessionStorage");
            var again = storage.GetItem(AgainKey);
            storage.RemoveItem(AgainKey);
            return again;
        }
        catch (Exception) { return null; }
    }

    /// <summary>The chat whose answer the page did not live to see. It is told once.</summary>
    public static string? Take()
    {
        try
        {
            using var storage = SpawnJSRuntime.Instance.Get<Storage>("sessionStorage");
            var chat = storage.GetItem(Key);
            storage.RemoveItem(Key);
            return chat;
        }
        catch (Exception) { return null; }
    }
}
