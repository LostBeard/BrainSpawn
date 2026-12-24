using BrainSpawn.Brain;

namespace BrainSpawn.Web.Brain;

/// <summary>Where things are made one after the other, and kept: the desktop app with its folder, or this page with the browser's private storage of this site.</summary>
public interface IWorkshop
{
    Task<WorkshopState> LookAsync();

    /// <summary>Starts it, or puts it behind the others. <see cref="LookAsync"/> tells how far it is.</summary>
    Task StartAsync(Creation wish);

    /// <summary>Ends it, or forgets why it has failed.</summary>
    Task StopAsync(string id);
    Task DeleteAsync(string id);

    /// <summary>Where the page finds the file of something that was made.</summary>
    Task<string> AddressAsync(Creation made);

    /// <summary>What is being made ends when this page is closed.</summary>
    bool NeedsPage => false;
}
