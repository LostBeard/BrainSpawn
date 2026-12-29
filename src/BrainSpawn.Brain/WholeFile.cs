namespace BrainSpawn.Brain;

/// <summary>
/// Saves a file whole or not at all: the old one is there until the new one is complete. On Windows, a file that another program has open (a virus scanner, a backup, an editor) can be neither replaced nor
/// deleted. Such a program is usually done after a moment, so this tries again for a few seconds before it gives up. Then the old file is untouched.
/// </summary>
public static class WholeFile
{
    /// <summary>In milliseconds, 3 s together.</summary>
    static readonly int[] Waits = [10, 20, 50, 100, 200, 400, 700, 700, 820];

    public static Task WriteAsync(string file, ReadOnlyMemory<byte> content) => TryAsync(async () =>
    {
        await File.WriteAllBytesAsync(file + ".new", content);
        File.Move(file + ".new", file, overwrite: true);
    });

    /// <summary>For those who hold a lock meanwhile.</summary>
    public static void Write(string file, ReadOnlySpan<byte> content)
    {
        for (var i = 0; ; i++)
        {
            try
            {
                File.WriteAllBytes(file + ".new", content);
                File.Move(file + ".new", file, overwrite: true);
                return;
            }
            catch (Exception ex) when (i < Waits.Length && IsInUse(ex)) { Thread.Sleep(Waits[i]); }
        }
    }

    /// <summary>Puts a file that was written elsewhere in its place.</summary>
    public static Task MoveAsync(string written, string file) => TryAsync(() => { File.Move(written, file, overwrite: true); return Task.CompletedTask; });

    /// <summary>Nothing happens when there is none.</summary>
    public static Task DeleteAsync(string file) => TryAsync(() => { if (File.Exists(file)) File.Delete(file); return Task.CompletedTask; });

    static async Task TryAsync(Func<Task> work)
    {
        for (var i = 0; ; i++)
        {
            try { await work(); return; }
            catch (Exception ex) when (i < Waits.Length && IsInUse(ex)) { await Task.Delay(Waits[i]); }
        }
    }

    /// <summary>Windows says "access denied" when the file to be replaced is open, and "sharing violation" or "lock violation" otherwise. A full disk or a missing folder does not get better by waiting.</summary>
    static bool IsInUse(Exception ex) => OperatingSystem.IsWindows() && (ex is UnauthorizedAccessException || ex is IOException && (ex.HResult & 0xFFFF) is 32 or 33);
}
