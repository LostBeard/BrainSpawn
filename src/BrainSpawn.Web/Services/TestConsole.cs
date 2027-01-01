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

    /// <summary>In the worker: asks the page what to try, before any model is loaded.</summary>
    public TestConsole()
    {
        _channel.OnMessage += e =>
        {
            if (e.GetData<string>() is not { } said || !said.StartsWith(Try)) return;
            SpawnDev.ILGPU.WebGPU.Backend.WebGPUBackend.DeferPipelineBuilds = !said.Contains('b');
            SpawnDev.ILGPU.WebGPU.Backend.WebGPUBackend.EnableDispatchBatching = !said.Contains('c');
            WriteLine($"[switch] '{said[Try.Length..]}': DeferPipelineBuilds {SpawnDev.ILGPU.WebGPU.Backend.WebGPUBackend.DeferPipelineBuilds}, EnableDispatchBatching {SpawnDev.ILGPU.WebGPU.Backend.WebGPUBackend.EnableDispatchBatching}");
        };
        _channel.PostMessage(Hello);
    }

    const string Try = "try ", Hello = "hello";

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
            var said = e.GetData<string>() ?? "";
            if (said == Hello) { _heard.PostMessage(Try + store.Get("test.switch")); return; }
            lines.Add(said.Replace('\n', ' '));
            if (lines.Count > 120) lines.RemoveAt(0);
            store.Set("test.console", string.Join('\n', lines));
        };
    }
}
