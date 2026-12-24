using System.Diagnostics;
using System.Text;

namespace BrainSpawn.TestTools;

/// <summary>
/// BrowserStack's tunnel (BROWSERSTACK_LOCAL is its program): a browser there sees one port of this computer as its own localhost, and nothing else of it. The credentials never appear in a message.
/// </summary>
public sealed class Tunnel : IDisposable
{
    public static string? Program => Environment.GetEnvironmentVariable("BROWSERSTACK_LOCAL");
    readonly Process _process;

    /// <summary>For "localIdentifier" of a session that uses it.</summary>
    public string Name { get; }

    Tunnel(Process process, string name) => (_process, Name) = (process, name);

    /// <summary>BROWSERSTACK_USERNAME or BROWSERSTACK_ACCESS_KEY, of this process or of this Windows user.</summary>
    public static string Credential(string name) => (Environment.GetEnvironmentVariable(name) ?? (OperatingSystem.IsWindows() ? Environment.GetEnvironmentVariable(name, EnvironmentVariableTarget.User) : null)) is { Length: > 0 } value ? value : throw new InvalidOperationException(name + " is not set.");

    public static async Task<Tunnel> StartAsync(int port)
    {
        var (key, name) = (Credential("BROWSERSTACK_ACCESS_KEY"), "hive-" + Guid.NewGuid().ToString("N")[..8]);
        var info = new ProcessStartInfo(Program ?? throw new InvalidOperationException("BROWSERSTACK_LOCAL is not set.")) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in new[] { "--key", key, "--local-identifier", name, "--only-automate", "--only", $"localhost,{port},0" }) info.ArgumentList.Add(argument);
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var said = new StringBuilder();
        var process = new Process { StartInfo = info, EnableRaisingEvents = true };
        void Hear(string? line)
        {
            if (line is null) return;
            lock (said) said.AppendLine(line);
            if (line.Contains("You can now access your local server")) ready.TrySetResult();
        }
        process.OutputDataReceived += (_, e) => Hear(e.Data);
        process.ErrorDataReceived += (_, e) => Hear(e.Data);
        process.Exited += (_, _) => ready.TrySetException(new InvalidOperationException("The tunnel has ended: " + said.ToString().Replace(key, "***")));
        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        var tunnel = new Tunnel(process, name);
        try { await ready.Task.WaitAsync(TimeSpan.FromSeconds(60)); return tunnel; }
        catch { tunnel.Dispose(); throw; }
    }

    public void Dispose()
    {
        if (!_process.HasExited) _process.Kill(entireProcessTree: true); // only the one this test started
        _process.Dispose();
    }
}
