namespace BrainSpawn.Desktop;

/// <summary>The desktop app has no console: what went wrong is written to desktop.log in the data folder, which starts over at 1 MB.</summary>
static class DesktopLog
{
    static readonly Lock Gate = new();
    static string? _file;

    public static void Open(string folder) => _file = Path.Combine(folder, "desktop.log");

    public static void Write(string text)
    {
        if (_file is null) return;
        lock (Gate)
        {
            try
            {
                if (File.Exists(_file) && new FileInfo(_file).Length > 1 << 20) File.Move(_file, _file + ".old", overwrite: true);
                File.AppendAllText(_file, $"{DateTime.UtcNow:yyyy-MM-dd HH:mm:ss} {text}{Environment.NewLine}");
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
