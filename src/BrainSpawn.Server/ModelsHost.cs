using BrainSpawn.Brain;
using SpawnDev.AI.Server;

namespace BrainSpawn.Server;

/// <summary>What the settings page shows about the folder with the models.</summary>
/// <param name="Free">Bytes that are free on its drive.</param>
/// <param name="Moving">While they are moved to another folder: how much is done, in percent.</param>
/// <param name="Problem">Why the last choice did not work, or why the chosen folder is not used.</param>
/// <param name="Own">The folder with model files of the user's own.</param>
public sealed record ModelsState(string Folder, long Bytes, long Free, int? Moving, string? Problem, OwnFolderState? Own = null);

/// <param name="Folder">Null: none was chosen.</param>
/// <param name="Files">How many model files are in it.</param>
public sealed record OwnFolderState(string? Folder, int Files, string? Problem);

/// <summary>What the models run on.</summary>
/// <param name="Chosen">By the user. Null: the best there is.</param>
/// <param name="Now">The one that is used: another than the chosen one when that is not there.</param>
/// <param name="Lost">Its driver was reset: nothing runs on it until BrainSpawn is started again.</param>
public sealed record ChipState(string? Chosen, string Now, IReadOnlyList<string> All, bool Lost = false);

/// <summary>Keeps the models where the user wants them, and owns the engine that runs them.</summary>
public sealed class ModelsHost : IAsyncDisposable
{
    readonly CancellationTokenSource _stop = new();
    Task _move = Task.CompletedTask;
    readonly DataFolder _data;
    readonly Action<string> _log;
    string? _problem, _ownProblem;

    /// <param name="device">See <see cref="NativeBrain"/>, also for <paramref name="others"/> and <paramref name="ollama"/>.</param>
    public ModelsHost(DataFolder data, Action<string> log, string? device = null, Func<IReadOnlyList<LocalModel>>? others = null, OllamaModelSource? ollama = null)
    {
        (_data, _log) = (data, log);
        Brain = new NativeBrain(Folder(), log, device, others, Path.Combine(data.Path, "models.json"), ollama) { ChosenChip = data.Settings.Chip, LongestChat = data.Settings.LongestChat, UseOthers = data.Settings.OtherModels, OwnFolder = data.Settings.OwnFolder,
            KeptFolder = Path.Combine(data.Path, "read-chats"), Choices = data.Settings.Models, Chosen = () => data.Change(s => s.Models = new(Brain!.Choices)) };
        _ = Task.Run(ForgetChatsAsync);
    }

    public NativeBrain Brain { get; }

    /// <summary>At the start and at the end: what was kept of long chats goes, when the user does not want to have it next time. At the start, too, because a computer can be switched off at any time.</summary>
    public async Task ForgetChatsAsync()
    {
        if (_data.Settings.KeepReadChats) return;
        try { await Brain.ForgetChatsAsync(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log($"what was kept of long chats could not be removed: {ex.Message}"); }
    }

    /// <summary>A drive that is not connected must not keep BrainSpawn from starting. The choice stays saved, so the folder is used again when it is back.</summary>
    string Folder()
    {
        var standard = Path.Combine(_data.Path, "models");
        if (_data.Settings.ModelsFolder is not { Length: > 0 } chosen) return standard;
        if (Directory.Exists(chosen)) return chosen;
        _problem = $"{chosen} isn't available. Connect the drive and restart BrainSpawn, or choose another folder. Until then, models are saved in {standard}.";
        _log(_problem);
        return standard;
    }

    public ChipState Chip => new(Brain.ChosenChip, Brain.ChipInUse, Brain.Chips, Brain.IsChipLost);

    public ModelsState State
    {
        get
        {
            var folder = new DirectoryInfo(Brain.Folder);
            var (bytes, free) = (0L, 0L);
            try { (bytes, free) = (folder.EnumerateFiles().Sum(f => f.Length), new DriveInfo(folder.FullName).AvailableFreeSpace); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _problem ??= ex.Message; } // the drive was taken out while we run
            return new(folder.FullName, bytes, free, _move.IsCompleted ? null : (int)((Brain.Moving ?? 0) * 100), _problem,
                new(Brain.OwnFolder, Brain.InOwnFolder, _ownProblem ?? (Brain.OwnFolder is { } own && !Directory.Exists(own) ? $"{own} isn't available right now. You can use its models again once it's back." : null)));
        }
    }

    /// <summary>Uses the model files of a folder from where they are. Nothing: those of no folder any more. <see cref="State"/> says what is wrong with it; the one before stays then.</summary>
    public void UseFolder(string? folder)
    {
        try
        {
            var own = string.IsNullOrWhiteSpace(folder) ? null : ModelsFolder.Own(folder, Brain.Folder);
            _data.Change(s => s.OwnFolder = own);
            (Brain.OwnFolder, _ownProblem) = (own, null);
        }
        catch (IOException ex) { _ownProblem = ex.Message; }
    }

    /// <summary>Starts moving the models to another folder. Comes back at once when it takes long; <see cref="State"/> says how far it is and what went wrong.</summary>
    public Task MoveAsync(string folder)
    {
        if (!_move.IsCompleted) return Task.CompletedTask; // not Brain.Moving: that is null until the engine has let go of the files, which can take seconds
        _problem = null;
        _move = Task.Run(async () =>
        {
            try { await Brain.MoveAsync(folder, to => _data.Change(s => s.ModelsFolder = to), _stop.Token); }
            catch (OperationCanceledException) { _log("moving the models was broken off: they stay where they were"); }
            catch (Exception ex) { _log($"the models were not moved: {_problem = ex.Message}"); }
        });
        return Task.WhenAny(_move, Task.Delay(400));
    }

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        await _move;
        await Brain.DisposeAsync();
        await ForgetChatsAsync();
    }
}
