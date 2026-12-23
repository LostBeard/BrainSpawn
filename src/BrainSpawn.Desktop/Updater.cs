using BrainSpawn.Server;
using Velopack;
using Velopack.Sources;

namespace BrainSpawn.Desktop;

/// <summary>
/// Finds, downloads and installs newer versions from the GitHub releases. The download happens in the background; it is only installed when
/// the user restarts BrainSpawn or it is started the next time.
/// </summary>
sealed class Updater
{
    const string Releases = "https://github.com/LostBeard/BrainSpawn";
    static readonly TimeSpan Every = TimeSpan.FromHours(12);

    readonly UpdateManager _manager;
    readonly SemaphoreSlim _one = new(1, 1);

    public Updater()
    {
        // BRAINSPAWN_UPDATES names a folder with releases instead: how the tests update an installed app without publishing one.
        IUpdateSource source = Environment.GetEnvironmentVariable("BRAINSPAWN_UPDATES") is { Length: > 0 } folder
            ? new SimpleFileSource(new DirectoryInfo(folder))
            : new GithubSource(Releases, null, prerelease: true); // every release is a preview until 1.0
        _manager = new UpdateManager(source);
        if (_manager.UpdatePendingRestart is { } waiting) State = new("ready", waiting.Version.ToString(), 100);
    }

    /// <summary>False for a copy that was not installed (a build folder): it cannot update itself.</summary>
    public bool Installed => _manager.IsInstalled;
    public string? Version => _manager.CurrentVersion?.ToString();
    public UpdateState State { get; private set; } = new("idle");

    public async Task WatchAsync(Func<bool> wanted, CancellationToken stop)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(10), stop); // starting up comes first
            while (true)
            {
                if (wanted()) await CheckAsync();
                await Task.Delay(Every, stop);
            }
        }
        catch (OperationCanceledException) { }
    }

    public async Task CheckAsync()
    {
        if (!Installed || State.Status == "ready" || !await _one.WaitAsync(0)) return;
        try
        {
            State = new("checking");
            var update = await _manager.CheckForUpdatesAsync();
            if (update is null) { State = new("current"); return; }
            var version = update.TargetFullRelease.Version.ToString();
            State = new("downloading", version);
            await _manager.DownloadUpdatesAsync(update, percent => State = new("downloading", version, percent));
            State = new("ready", version, 100);
        }
        catch (Exception ex) // no network, no release yet, a damaged download: the running version keeps working
        {
            DesktopLog.Write("update: " + ex);
            State = new("failed", Error: ex.Message);
        }
        finally { _one.Release(); }
    }

    /// <summary>Hands the downloaded update to Velopack, which waits for this process to end, installs it and starts BrainSpawn again.</summary>
    public bool InstallAfterExit(string[] arguments)
    {
        if (_manager.UpdatePendingRestart is not { } update) return false;
        _manager.WaitExitThenApplyUpdates(update, silent: true, restart: true, arguments);
        return true;
    }
}
