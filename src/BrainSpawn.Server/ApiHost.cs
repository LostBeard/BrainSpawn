using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using BrainSpawn.Brain;
using BrainSpawn.Hive;

namespace BrainSpawn.Server;

/// <summary>Whether other programs are answered, and where.</summary>
/// <param name="On">The user wants it.</param>
/// <param name="Address">Where it answers now, "http://127.0.0.1:11434". Null when it does not.</param>
/// <param name="Problem">Why it does not, although the user wants it.</param>
/// <param name="Network">The user wants other devices to be answered too.</param>
/// <param name="Addresses">Where those find it now. Empty when they do not.</param>
/// <param name="Hive">The user wants the models of the hive's other devices to be offered, too.</param>
public sealed record ApiState(bool On, int Port, string? Address, string? Problem, bool Network, IReadOnlyList<string> Addresses, IReadOnlyList<ApiKeyState> Keys, bool Hive = false);

/// <summary>A key as the settings page shows it.</summary>
public sealed record ApiKeyState(string Start, string Name, DateTime Added, long Limit = 0, string? Per = null, long Used = 0);

/// <summary>Keeps the <see cref="ApiServer"/> as the settings want it. While its port is taken, by Ollama for example, it says so and tries again by itself.</summary>
public sealed class ApiHost(NativeBrain brain, DataFolder data, Action<string> log, HiveHome? hive = null) : IAsyncDisposable
{
    readonly HiveModels? _others = hive is null ? null : new(brain, hive);
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(2) };
    readonly SemaphoreSlim _changing = new(1, 1);
    readonly CancellationTokenSource _stop = new();
    ApiServer? _server;
    int _port;
    bool _network;
    string? _problem;
    Task? _watching;

    /// <summary>How long it waits before it tries a taken port again.</summary>
    public TimeSpan Again { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>The address to listen on for the network. By default all there are. BRAINSPAWN_NETWORK chooses one, for a computer that is in several networks.</summary>
    static IPAddress NetworkAddress => IPAddress.TryParse(Environment.GetEnvironmentVariable("BRAINSPAWN_NETWORK"), out var chosen) ? chosen : IPAddress.Any;

    public ApiKeys Keys { get; } = new(data);

    public ApiState State => new(data.Settings.Api, data.Settings.ApiPort, _server?.Address, _problem, data.Settings.ApiNetwork,
        _server is not null && _network ? [.. Addresses().Select(a => $"http://{a}:{_port}")] : [], [.. Keys.All.Select(k => new ApiKeyState(k.Start, k.Name, k.Added, k.Limit, k.Per, Keys.UsedBy(k)))], data.Settings.ApiHive);

    /// <summary>Those of the networks that lead somewhere: a virtual one without a gateway is of no use to a phone.</summary>
    static IEnumerable<IPAddress> Addresses() => !IPAddress.Any.Equals(NetworkAddress) ? [NetworkAddress]
        : NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel))
            .Select(n => n.GetIPProperties()).Where(p => p.GatewayAddresses.Any(g => !g.Address.Equals(IPAddress.Any)))
            .SelectMany(p => p.UnicastAddresses).Select(a => a.Address).Where(a => a.AddressFamily == AddressFamily.InterNetwork);

    /// <summary>Starts, stops or moves the server, whatever the settings say now.</summary>
    public async Task ApplyAsync()
    {
        await _changing.WaitAsync();
        try
        {
            var (on, port, network) = (data.Settings.Api, data.Settings.ApiPort, data.Settings.ApiNetwork);
            if (_server is not null && (!on || port != _port || network != _network))
            {
                await _server.DisposeAsync();
                _server = null;
                log("other programs are no longer answered");
            }
            if (!on) _problem = null;
            else if (_server is null)
            {
                var problem = await StartAsync(port, network);
                if (problem != _problem) log(problem ?? $"other programs are answered at {_server!.Address}");
                else if (problem is null) log($"other programs are answered at {_server!.Address}");
                _problem = problem;
            }
        }
        finally { _changing.Release(); }
        _watching ??= WatchAsync();
    }

    async Task<string?> StartAsync(int port, bool network)
    {
        if (port == data.Settings.AppPort) return $"BrainSpawn's own window uses port {port}. Choose a different port here.";
        // Asked first: Windows lets two programs share a port when one of them listens on every address and the other on this one alone.
        if (IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(l => l.Port == port)) return await WhoseAsync(port);
        try
        {
            _server = await ApiServer.StartAsync(brain, port, network ? NetworkAddress : null, Keys,
                (from, method, path, body, answer) => _others is not null && data.Settings.ApiHive ? _others.HandleAsync(from, method, path, body, answer) : brain.HandleProgramAsync(from, method, path, body, answer));
            (_port, _network) = (port, network);
            return null;
        }
        catch (IOException) { return await WhoseAsync(port); }
        catch (Exception ex) { return $"Port {port} can't be used: {ex.Message}"; }
    }

    async Task<string> WhoseAsync(int port)
    {
        var ollama = false;
        try { ollama = (await Http.GetStringAsync($"http://127.0.0.1:{port}/")).Trim() == "Ollama is running"; }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { log($"whoever uses port {port} did not answer: {ex.Message}"); } // some other program, which speaks something else
        return ollama
            ? $"Ollama is running and uses port {port}. Quit Ollama to use this port for BrainSpawn, or choose a different port here."
            : $"Another program is using port {port}. Choose a different port here.";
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
