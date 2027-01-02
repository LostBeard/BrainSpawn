namespace BrainSpawn.Server;

/// <summary>What the settings page shows and changes about the desktop app.</summary>
/// <param name="Data">The folder with everything of the user's. It stays when the app is uninstalled.</param>
public sealed record DesktopState(string Version, bool Installed, bool StartWithWindows, bool CloseToTray, bool AutoUpdate, UpdateState Update, ApiState Api, int LongestChat, ModelsState Models, bool OtherModels, ChipState Chip, string? Data = null, bool ClaudeCode = false, bool KeepReadChats = false);

/// <param name="Status">One of: idle, checking, current, downloading, ready, failed.</param>
/// <param name="Version">The newer version, when there is one.</param>
public sealed record UpdateState(string Status, string? Version = null, int Percent = 0, string? Error = null);

/// <summary>A change from the settings page. Null leaves a setting as it is.</summary>
/// <param name="Chip">Empty: the best there is.</param>
/// <param name="OwnFolder">Empty: none any more.</param>
public sealed record DesktopChange(bool? StartWithWindows = null, bool? CloseToTray = null, bool? AutoUpdate = null, bool? Api = null, int? ApiPort = null, int? LongestChat = null, string? ModelsFolder = null, bool? OtherModels = null, bool? ApiNetwork = null, string? Chip = null, bool? ApiHive = null, string? OwnFolder = null, bool? KeepReadChats = null);

/// <summary>A new key for a device, and what the user calls it. The answer has the key itself, this one time.</summary>
public sealed record NewKey(string? Name, string? Key = null);

/// <summary>How many tokens the device with this key may use in a day, a week or a month. 0: as many as it likes.</summary>
public sealed record KeyLimit(string Start, long Tokens, string? Per = null);

/// <summary>A website to open in the user's own browser.</summary>
public sealed record DesktopLink(string Url);

/// <summary>The desktop app, as the web app in its window sees it. A server without a desktop has none.</summary>
public interface IDesktopHost
{
    DesktopState State { get; }
    Task ChangeAsync(DesktopChange change);
    /// <summary>Makes a key for another device and returns it.</summary>
    string AddKey(string? name);
    bool RemoveKey(string start);
    /// <summary>False when there is no such key.</summary>
    bool LimitKey(KeyLimit limit);
    void CheckForUpdates();
    /// <summary>Shows the system's window for choosing a folder, and moves the models to the chosen one.</summary>
    void BrowseForModels();
    /// <summary>The same for a folder with model files of the user's own. They stay where they are.</summary>
    void BrowseForOwn();
    /// <summary>Asks for a folder and starts Claude Code in it, with this model of ours.</summary>
    void StartClaudeCode(string model, int chat);
    /// <summary>Ends BrainSpawn and starts it again, with the downloaded update when there is one. False when that cannot be done.</summary>
    bool Restart();
    /// <summary>Opens a website in the user's own browser. The server only passes on http and https addresses.</summary>
    void OpenLink(Uri address);
    /// <summary>Shows the folder with what was made, in the system's own window for folders.</summary>
    void ShowLibrary();
}
