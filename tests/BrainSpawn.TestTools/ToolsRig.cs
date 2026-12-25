using System.Diagnostics;

namespace BrainSpawn.TestTools;

/// <summary>Finds the MCP server of the tests, and starts it at an address. Compiled into each test project.</summary>
sealed class ToolsRig : IAsyncDisposable
{
    readonly Process _process;

    ToolsRig(Process process, string address) => (_process, Address) = (process, address);

    /// <summary>The program, for whoever starts it by itself.</summary>
    public static string Program { get; } = Find();

    public string Address { get; }

    static string Find()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "BrainSpawn.slnx"))) folder = folder.Parent;
        return Path.Combine(folder!.FullName, "tests", "BrainSpawn.TestTools", "bin", "Release", "net10.0", "BrainSpawn.TestTools" + (OperatingSystem.IsWindows() ? ".exe" : ""));
    }

    /// <param name="key">What it wants to be asked with. Null: nothing.</param>
    /// <param name="signIn">How users sign in, as Desk.cs says it. Null: they do not.</param>
    /// <param name="desk">The file in which it says who came.</param>
    /// <param name="lasts">Seconds that a token is good.</param>
    public static async Task<ToolsRig> ServeAsync(string? key = null, string? notes = null, int port = 0, string? signIn = null, string? desk = null, int lasts = 3600)
    {
        var start = new ProcessStartInfo(Program, ["http", port.ToString()]) { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
        (start.Environment["KEY"], start.Environment["NOTES"]) = (key ?? "", notes ?? "");
        (start.Environment["SIGNIN"], start.Environment["DESK"], start.Environment["LASTS"]) = (signIn ?? "", desk ?? "", lasts.ToString());
        var process = Process.Start(start)!;
        using var patience = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        return new(process, await process.StandardOutput.ReadLineAsync(patience.Token) ?? throw new InvalidOperationException("The server with tools did not start."));
    }

    public async ValueTask DisposeAsync()
    {
        _process.Kill();
        await _process.WaitForExitAsync();
        _process.Dispose();
    }
}
