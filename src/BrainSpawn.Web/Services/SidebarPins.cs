namespace BrainSpawn.Web.Services;

/// <summary>Which pages stand in the sidebar. The others are under "More", also those that a later version brings.</summary>
public sealed class SidebarPins(LocalStore store, DesktopClient desktop)
{
    public const string Key = "brainspawn.sidebar";
    static readonly AppPage[] First = [AppNav.Projects, AppNav.Assistants, AppNav.Models, AppNav.Create, AppNav.Library, AppNav.Hive];

    /// <summary>A new chat begins there, so it always stays.</summary>
    public IEnumerable<AppPage> Choices => AppNav.Here(desktop.Available).Where(p => p != AppNav.Chat);

    HashSet<string>? _pinned;
    HashSet<string> Pinned => _pinned ??= store.Get(Key) is { } saved ? [.. saved.Split(',')] : [.. First.Select(p => p.Path)];

    public bool Has(AppPage page) => page == AppNav.Chat || Pinned.Contains(page.Path);

    public void Set(AppPage page, bool pinned)
    {
        if (pinned) Pinned.Add(page.Path); else Pinned.Remove(page.Path);
        store.Set(Key, string.Join(',', Choices.Where(Has).Select(p => p.Path)));
    }
}
