using System.Net.Http.Json;
using System.Text;
using BrainSpawn.Brain;
using BrainSpawn.Hive;
using SpawnDev.SpawnJS;

namespace BrainSpawn.Web.Brain;

/// <summary>The hive, when the desktop app around this page is in it: it stays connected while no window is open.</summary>
public sealed class DesktopHive : IHive, IDisposable
{
    readonly HttpClient _http;
    readonly CancellationTokenSource _stop = new();

    public DesktopHive(SpawnJSRuntime js)
    {
        _http = new() { BaseAddress = new Uri(js.AppBaseUri), Timeout = Timeout.InfiniteTimeSpan };
        _ = WatchAsync();
    }

    public HiveState State { get; private set; } = new(false, false, true, []);
    public bool TakesFiles => true;
    public event Action? Changed;

    readonly TaskCompletionSource _known = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Task Known => _known.Task;

    /// <summary>The app answers when something has changed.</summary>
    async Task WatchAsync()
    {
        var address = "brain/hive";
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                if (await _http.GetFromJsonAsync(address, HiveJson.Default.HiveState, _stop.Token) is { } now && now.Version != State.Version) Show(now);
                address = $"brain/hive?after={State.Version}";
                _known.TrySetResult();
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex)
            {
                Console.WriteLine($"[hive] the app says nothing: {ex.Message}");
                _known.TrySetResult();
                await Task.Delay(2000);
            }
        }
    }

    void Show(HiveState now)
    {
        State = now;
        Changed?.Invoke();
    }

    public Task ConnectAsync() => Task.CompletedTask; // it always is
    public Task BeginAsync(string name) => WishAsync("begin", new(Name: name));
    public Task InviteAsync() => WishAsync("invite", new());
    public Task AnswerAsync(bool same) => WishAsync("answer", new(Yes: same));
    public Task StopInvitingAsync() => WishAsync("stop-inviting", new());
    public Task JoinAsync(string link, string name) => WishAsync("join", new(Name: name, Link: link));
    public Task StopJoiningAsync() => WishAsync("stop-joining", new());
    public Task LeaveAsync() => WishAsync("leave", new());
    public Task RemoveAsync(string id) => WishAsync("remove", new(Id: id));
    public Task MakeOwnerAsync(string id) => WishAsync("make-owner", new(Id: id));
    public Task SettleAsync(string id) => WishAsync("settle", new(Id: id));
    public Task LendAsync(bool lends) => WishAsync("lend", new(Yes: lends));
    public Task LendAssistantsAsync(bool lends) => WishAsync("lend-assistants", new(Yes: lends));

    public Task TakeModelsAsync(bool takes) => WishAsync("take-models", new(Yes: takes));

    public async Task<string?> ChooseAsync(string model, IReadOnlyCollection<string> without, CancellationToken stop)
    {
        using var response = await _http.PostAsJsonAsync("brain/hive/choose?model=" + Uri.EscapeDataString(model), [.. without], BrainJson.Default.ListString, stop);
        if (!response.IsSuccessStatusCode) throw new IOException($"The app returned an error ({(int)response.StatusCode}).");
        return await response.Content.ReadFromJsonAsync(HiveJson.Default.String, stop);
    }

    async Task WishAsync(string what, HiveWish wish)
    {
        using var response = await _http.PostAsJsonAsync("brain/hive/" + what, wish, HiveJson.Default.HiveWish);
        if (!response.IsSuccessStatusCode) throw new IOException(await response.Content.ReadAsStringAsync() is { Length: > 0 } sentence ? sentence : $"The app returned an error ({(int)response.StatusCode}).");
    }

    public async Task AskAsync(string device, string method, string path, string? body, Action<string> onLine, CancellationToken stop)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"brain/hive/ask?device={Uri.EscapeDataString(device)}&method={method}&path={Uri.EscapeDataString(path)}") { Content = new StringContent(body ?? "", Encoding.UTF8, "application/json") };
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stop);
        if (!response.IsSuccessStatusCode) throw new IOException($"The app returned an error ({(int)response.StatusCode}).");
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(stop));
        while (await reader.ReadLineAsync(stop) is { } line) onLine(line);
    }

    public void Dispose()
    {
        _stop.Cancel();
        _http.Dispose();
    }
}
