using System.Net.NetworkInformation;
using BrainSpawn.Brain;

namespace BrainSpawn.Server;

/// <summary>Whether other programs are answered, and where.</summary>
/// <param name="On">The user wants it.</param>
/// <param name="Address">Where it answers now, "http://127.0.0.1:11434". Null when it does not.</param>
/// <param name="Problem">Why it does not, although the user wants it.</param>
public sealed record ApiState(bool On, int Port, string? Address, string? Problem);

/// <summary>Keeps the <see cref="ApiServer"/> as the settings want it. While its port is taken, by Ollama for example, it says so and tries again by itself.</summary>
public sealed class ApiHost(NativeBrain brain, DataFolder data, Action<string> log) : IAsyncDisposable
{
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(2) };
    readonly SemaphoreSlim _changing = new(1, 1);
    readonly CancellationTokenSource _stop = new();
    ApiServer? _server;
    int _port;
    string? _problem;
    Task? _watching;

    /// <summary>How long it waits before it tries a taken port again.</summary>
    public TimeSpan Again { get; init; } = TimeSpan.FromSeconds(15);

    public ApiState State => new(data.Settings.Api, data.Settings.ApiPort, _server?.Address, _problem);

    /// <summary>Starts, stops or moves the server, whatever the settings say now.</summary>
    public async Task ApplyAsync()
    {
        await _changing.WaitAsync();
        try
        {
            var (on, port) = (data.Settings.Api, data.Settings.ApiPort);
            if (_server is not null && (!on || port != _port))
            {
                await _server.DisposeAsync();
                _server = null;
                log("other programs are no longer answered");
            }
            if (!on) _problem = null;
            else if (_server is null)
            {
                var problem = await StartAsync(port);
                if (problem != _problem) log(problem ?? $"other programs are answered at {_server!.Address}");
                else if (problem is null) log($"other programs are answered at {_server!.Address}");
                _problem = problem;
            }
        }
        finally { _changing.Release(); }
        _watching ??= WatchAsync();
    }

    async Task<string?> StartAsync(int port)
    {
        if (port == data.Settings.AppPort) return $"BrainSpawn's own window uses port {port}. Choose another port here.";
        // Asked first: Windows lets two programs share a port when one of them listens on every address and the other on this one alone.
        if (IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(l => l.Port == port)) return await WhoseAsync(port);
        try { _server = await ApiServer.StartAsync(brain, port); _port = port; return null; }
        catch (IOException) { return await WhoseAsync(port); }
        catch (Exception ex) { return $"Port {port} cannot be used: {ex.Message}"; }
    }

    static async Task<string> WhoseAsync(int port)
    {
        var ollama = false;
        try { ollama = (await Http.GetStringAsync($"http://127.0.0.1:{port}/")).Trim() == "Ollama is running"; }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { } // some other program, which speaks something else
        return ollama
            ? $"Ollama is running and uses port {port}. Quit Ollama to have BrainSpawn answer there, or choose another port here."
            : $"Another program uses port {port}. Choose another port here.";
    }

    async Task WatchAsync()
    {
        try
        {
            while (true)
            {
                await Task.Delay(Again, _stop.Token);
                if (data.Settings.Api && _server is null) await ApplyAsync();
            }
        }
        catch (OperationCanceledException) { }
    }

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        if (_watching is not null) await _watching;
        if (_server is not null) await _server.DisposeAsync();
        _server = null;
    }
}
