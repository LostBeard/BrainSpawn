using BrainSpawn.Brain;
using SpawnDev.SpawnJS;
using SpawnDev.SpawnJS.JSObjects;

namespace BrainSpawn.Web.Services;

/// <summary>
/// In a browser the user signs in in another tab, and comes back there: to this app's own address, with the answer behind it. That tab hands it to the one that waits, which alone
/// knows the secret that goes with it.
/// </summary>
public sealed class TabWayBack : IDisposable
{
    const string Channel = "brainspawn.signed-in", Got = "got ";
    readonly BroadcastChannel _channel = new(Channel);
    readonly WayBack _back;

    public TabWayBack(WayBack back, SpawnJSRuntime js)
    {
        _back = back;
        back.Address = new Uri(js.AppBaseUri);
        _channel.OnMessage += OnMessage;
    }

    void OnMessage(MessageEvent e)
    {
        if (e.GetData<string>() is { } query && query.StartsWith('?') && _back.Arrived(query)) _channel.PostMessage(Got + query);
    }

    /// <summary>What this tab was opened with, when that is somebody who comes back. It is taken out of the address, and so out of the browser's history.</summary>
    public static string? Take(SpawnJSRuntime js)
    {
        using var window = js.Get<Window>("window");
        using var location = window.Location;
        var query = location.Search;
        if (string.IsNullOrEmpty(query) || !WayBack.IsAnswer(WayBack.Read(query))) return null;
        using var history = window.History;
        history.ReplaceState(null!, "", location.PathName);
        return query;
    }

    /// <summary>Hands it over.</summary>
    /// <returns>False when no tab waits for it.</returns>
    public static async Task<bool> BringAsync(string query, TimeSpan patience)
    {
        using var channel = new BroadcastChannel(Channel);
        var got = new TaskCompletionSource();
        void OnAnswer(MessageEvent e) { if (e.GetData<string>() == Got + query) got.TrySetResult(); }
        channel.OnMessage += OnAnswer;
        try
        {
            channel.PostMessage(query);
            await got.Task.WaitAsync(patience);
            return true;
        }
        catch (TimeoutException) { return false; }
        finally
        {
            channel.OnMessage -= OnAnswer;
            channel.Close();
        }
    }

    public void Dispose()
    {
        _channel.OnMessage -= OnMessage;
        _channel.Close();
        _channel.Dispose();
    }
}
