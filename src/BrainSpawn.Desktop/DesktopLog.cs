using System.Text;

namespace BrainSpawn.Desktop;

/// <summary>The desktop app has no console: what went wrong is written to desktop.log in the data folder, which starts over at 1 MB.</summary>
static class DesktopLog
{
    static readonly Lock Gate = new();
    static string? _file;
    static StreamWriter? _open;
    static readonly string Home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public static void Open(string folder)
    {
        _file = Path.Combine(folder, "desktop.log");
        Console.SetOut(new EngineLines(Console.Out));
    }

    /// <summary>The user's own folder, which has their name in it, becomes "~": people attach this file to public reports.</summary>
    public static void Write(string text)
    {
        if (_file is null) return;
        if (Home.Length > 3) text = text.Replace(Home, "~", StringComparison.OrdinalIgnoreCase).Replace(Home.Replace('\\', '/'), "~", StringComparison.OrdinalIgnoreCase);
        lock (Gate)
        {
            try
            {
                if (_open?.BaseStream.Length > 1 << 20 || _open is null && File.Exists(_file) && new FileInfo(_file).Length > 1 << 20)
                {
                    _open?.Dispose();
                    _open = null;
                    File.Move(_file, _file + ".old", overwrite: true);
                }
                // It stays open, because opening it took longer than writing a line, and others may read, move or delete it all the same.
                _open ??= new StreamWriter(new FileStream(_file, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete)) { AutoFlush = true };
                _open.BaseStream.Seek(0, SeekOrigin.End); // a second BrainSpawn that is started for a moment may have written, too
                _open.WriteLine($"{DateTime.UtcNow:yyyy-MM-dd HH:mm:ss} {text}");
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>
    /// What the engine says about itself on the console, which nobody sees here: how much of a model is on the card, and whether a small model drafts for it.
    /// Only lines of these, which hold numbers and names of models, and never anything of a chat.
    /// </summary>
    sealed class EngineLines(TextWriter console) : TextWriter
    {
        static readonly string[] Wanted = ["[SpawnDev.AI]", "[GgufGenerator]", "[ExpertStore]"];
        string? _last;

        public override Encoding Encoding => console.Encoding;
        public override void Write(char value) => console.Write(value);
        public override void Write(string? value) => console.Write(value);
        public override void Flush() => console.Flush();

        public override void WriteLine(string? value)
        {
            console.WriteLine(value);
            if (value is null || value == _last || !Array.Exists(Wanted, w => value.StartsWith(w, StringComparison.Ordinal))) return;
            DesktopLog.Write(_last = value);
        }
    }
}
