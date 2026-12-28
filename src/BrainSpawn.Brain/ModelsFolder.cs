namespace BrainSpawn.Brain;

/// <summary>Checks a folder the user chose for the models, and moves them there. Models are gigabytes each, and the system disk is often the smallest one.</summary>
public static class ModelsFolder
{
    /// <summary>The name of the folder that is added when the chosen one is used for other things already.</summary>
    public const string Name = "BrainSpawn models";

    /// <summary>
    /// The folder to use for a choice: the chosen one when it is new, empty or ours, otherwise a folder of our own inside it. The models never lie between other files.
    /// Throws an <see cref="IOException"/> with a sentence for the user when it cannot be used.
    /// </summary>
    public static string Prepare(string chosen)
    {
        chosen = chosen.Trim().Trim('"');
        if (!Path.IsPathFullyQualified(chosen)) throw new IOException("Enter the full path of a folder, including the drive.");
        try
        {
            var folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(chosen));
            if (File.Exists(folder)) throw new IOException($"{folder} is a file, not a folder.");
            if (Path.GetFileName(folder) != Name && Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any()) folder = Path.Combine(folder, Name);
            Directory.CreateDirectory(folder);
            using (new FileStream(Path.Combine(folder, $".{Guid.NewGuid():N}"), FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose)) { } // may we write here?
            return folder;
        }
        catch (DirectoryNotFoundException) { throw new IOException($"Drive {Path.GetPathRoot(chosen)} isn't available."); }
        catch (UnauthorizedAccessException) { throw new IOException($"BrainSpawn doesn't have permission to write to {chosen}."); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException) { throw new IOException($"{chosen} isn't a valid folder name."); }
    }

    /// <summary>A folder with model files of the user's own. It is only read. Throws an <see cref="IOException"/> with a sentence for the user when it cannot be used.</summary>
    /// <param name="downloads">Where BrainSpawn keeps its models.</param>
    public static string Own(string chosen, string downloads)
    {
        chosen = chosen.Trim().Trim('"');
        if (!Path.IsPathFullyQualified(chosen)) throw new IOException("Enter the full path of a folder, including the drive.");
        string folder;
        try { folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(chosen)); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException) { throw new IOException($"{chosen} isn't a valid folder name."); }
        if (File.Exists(folder)) throw new IOException($"{folder} is a file. Choose the folder that contains it.");
        if (!Directory.Exists(folder)) throw new IOException($"{folder} doesn't exist.");
        if (string.Equals(folder, Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)), StringComparison.OrdinalIgnoreCase)) throw new IOException("Choose the folder that contains the model files. Searching the whole drive would take too long.");
        if (string.Equals(folder, Path.TrimEndingDirectorySeparator(downloads), StringComparison.OrdinalIgnoreCase)) throw new IOException("BrainSpawn already uses this folder for its own models.");
        return folder;
    }

    /// <summary>
    /// Copies every file, then checks that all of them have arrived. Nothing is removed from the old folder. When it fails or is stopped, what was copied so far is removed again.
    /// </summary>
    /// <param name="report">Gets the share that is done, 0 to 1.</param>
    public static async Task CopyAsync(string from, string to, long spare, Action<double> report, CancellationToken stop)
    {
        var files = new DirectoryInfo(from).GetFiles();
        var (all, done) = (files.Sum(f => f.Length), 0L);
        if (new DriveInfo(to).AvailableFreeSpace is var free && free < all + spare)
            throw new IOException(FormattableString.Invariant($"There isn't enough space. The models take up {all / 1e9:0.0} GB, {spare / 1e9:0.0} GB must stay free, and only {free / 1e9:0.0} GB is available."));
        var copied = new List<string>();
        try
        {
            // The small files say that a model is complete, so they come last: a copy that breaks off never looks like a whole model.
            foreach (var file in files.OrderByDescending(f => f.Length))
            {
                var target = Path.Combine(to, file.Name);
                if (new FileInfo(target) is { Exists: true } there && there.Length == file.Length && there.LastWriteTimeUtc == file.LastWriteTimeUtc) { done += file.Length; continue; } // from an earlier move
                copied.Add(target);
                await using (var source = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.Asynchronous | FileOptions.SequentialScan))
                await using (var copy = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None, 1, FileOptions.Asynchronous))
                {
                    var piece = new byte[4 * 1024 * 1024];
                    while (await source.ReadAsync(piece, stop) is > 0 and var read)
                    {
                        await copy.WriteAsync(piece.AsMemory(0, read), stop);
                        report(all == 0 ? 1 : (double)(done += read) / all);
                    }
                    copy.Flush(flushToDisk: true);
                }
                File.SetLastWriteTimeUtc(target, file.LastWriteTimeUtc);
            }
            foreach (var file in files)
                if (new FileInfo(Path.Combine(to, file.Name)) is not { Exists: true } copy || copy.Length != file.Length) throw new IOException($"{file.Name} wasn't copied completely.");
        }
        catch
        {
            foreach (var path in copied) try { File.Delete(path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }
}
