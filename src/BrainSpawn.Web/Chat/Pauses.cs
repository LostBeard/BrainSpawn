using SpawnDev.SpawnJS;

namespace BrainSpawn.Web.Chat;

/// <summary>For long work in the page: while it goes on, nothing is drawn and no click is heard. So it stops for a moment every now and then.</summary>
public sealed class Pauses(SpawnJSRuntime js)
{
    const int Seen = 25; // ms: one picture of the page may be left out for it
    const int Hidden = 1000; // ms: a browser lets a page that is out of sight wait a second in each pause

    long _since = Environment.TickCount64;

    /// <summary>Costs next to nothing when it is not time yet.</summary>
    public async ValueTask TakeAsync()
    {
        var worked = Environment.TickCount64 - _since;
        if (worked < Seen || worked < Hidden && js.Get<bool>("document.hidden")) return;
        await Task.Delay(1);
        _since = Environment.TickCount64;
    }
}
