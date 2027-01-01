using BrainSpawn.Brain;
using SpawnDev.SpawnJS.JSObjects;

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

    /// <summary>Puts a picture of the user's into the library (<see cref="Creation.Given"/>).</summary>
    /// <param name="picture">As a PNG file, not larger than <see cref="PictureFile"/> makes it.</param>
    /// <param name="name">What its file was called.</param>
    Task<Creation> KeepAsync(Blob picture, string name, int width, int height);

    /// <summary>Puts the voice of a person into the library (<see cref="Creation.Recording"/>).</summary>
    /// <param name="wave">The sound file: <see cref="RecordedVoice.ToRead"/>, read aloud. It is listened to, and not kept when other words are heard. The error says so.</param>
    /// <param name="name">Whose voice it is.</param>
    Task<Creation> KeepVoiceAsync(Blob wave, string name);

    /// <summary>The file of something that was made. It is not read by this. Null: it is gone.</summary>
    Task<Blob?> OpenAsync(Creation made);

    /// <summary>Puts something from a backup into the library, as it was. What is here already stays.</summary>
    /// <param name="made">What <see cref="Creation.ForBackup"/> lets through.</param>
    Task RestoreAsync(Creation made, Blob file);

    /// <summary>Where the page finds the file of something that was made.</summary>
    Task<string> AddressAsync(Creation made);

    /// <summary>What is being made ends when this page is closed.</summary>
    bool NeedsPage => false;
}
