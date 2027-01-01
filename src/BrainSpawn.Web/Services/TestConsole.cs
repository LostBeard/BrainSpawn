using System.Diagnostics;
using System.Text;
using SpawnDev.SpawnJS.JSObjects;

namespace BrainSpawn.Web.Services;

/// <summary>TEST PAGE ONLY: what the worker writes to its console, in localStorage, because nobody can read the console of a phone from outside.</summary>
public sealed class TestConsole : TextWriter
{
    const string Name = "brainspawn.test-console";
    readonly BroadcastChannel _channel = new(Name);
    readonly TextWriter _before = Console.Out;
    readonly Stopwatch _clock = Stopwatch.StartNew();
    static BroadcastChannel? _heard;

    public override Encoding Encoding => Encoding.UTF8;
    public override void Write(char value) => _before.Write(value);
    public override void Write(string? value) => _before.Write(value);
    public override void WriteLine(string? value)
    {
        _before.WriteLine(value);
        try { _channel.PostMessage($"{_clock.ElapsedMilliseconds} {(value is { Length: > 220 } ? value[..220] : value)}"); } catch (Exception) { } // a line less
    }

    public static void Keep(LocalStore store)
    {
        var lines = new List<string>();
        store.Set("test.console", "");
        _heard = new(Name);
        _heard.OnMessage += e =>
        {
            lines.Add((e.GetData<string>() ?? "").Replace('\n', ' '));
            if (lines.Count > 120) lines.RemoveAt(0);
            store.Set("test.console", string.Join('\n', lines));
        };
    }
}
