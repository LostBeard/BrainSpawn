using System.Text.RegularExpressions;
using SpawnDev.SpawnJS;

namespace BrainSpawn.Web.Services;

/// <summary>
/// Notices that the website has a newer version than this page, which may be open for days. The start file of .NET lists the program's files, and their names change with each build. What this page runs
/// comes from the browser's cache; what there is now from the website, which answers "not changed" in a few bytes. Nothing is loaded again without the user.
/// </summary>
public sealed partial class NewerPage(SpawnJSRuntime js)
{
    const string Start = "_framework/dotnet.js";
    static readonly TimeSpan Between = TimeSpan.FromMinutes(30);
    bool _watching;

    public event Action? Changed;

    public bool Ready { get; private set; }

    public async Task WatchAsync()
    {
        if (_watching) return;
        _watching = true;
        var mine = await NameAsync("force-cache");
        while (mine is not null && !Ready)
        {
            await Task.Delay(Between);
            if (await NameAsync("no-cache") is not { } now || now == mine) continue;
            Ready = true;
            Changed?.Invoke();
        }
    }

    public void Take()
    {
        using var location = js.WindowThis!.Location;
        location.Reload();
    }

    async Task<string?> NameAsync(string cache)
    {
        try
        {
            using var answer = await js.Fetch(js.AppBaseUri + Start, new FetchOptions { Cache = cache });
            return answer.Ok && Program().Match(await answer.Text()) is { Success: true } found ? found.Value : null;
        }
        catch { return null; } // offline: later, then
    }

    [GeneratedRegex(@"BrainSpawn\.Web\.[a-z0-9]+\.wasm")]
    private static partial Regex Program();
}
