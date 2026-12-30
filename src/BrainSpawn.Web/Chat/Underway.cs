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
