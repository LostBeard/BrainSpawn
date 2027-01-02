using SpawnDev.SpawnJS;
using SpawnDev.SpawnJS.JSObjects;

namespace BrainSpawn.Web.Services;

/// <summary>
/// The website as an app with its own window and icon. Chrome and Edge let the page ask, with a button of its own; Safari leaves it to its menu. What is opened from the icon's menu comes to the window
/// that is already there (app.webmanifest), which a running answer survives.
/// </summary>
public sealed class InstallApp : IDisposable
{
    const string Kept = "brainspawnInstall"; // index.html keeps the browser's offer there
    readonly SpawnJSRuntime _js;
    readonly AppNav _nav;
    readonly Window? _window;
    ActionCallback<LaunchParams>? _opened;

    public InstallApp(SpawnJSRuntime js, AppNav nav)
    {
        (_js, _nav) = (js, nav);
        if (!js.IsWindow) return;
        _window = js.Get<Window>("window");
        _window.OnBeforeInstallPrompt += OnOffer;
        _window.OnAppInstalled += OnInstalled;
    }

    public event Action? Changed;

    /// <summary>The browser would install it now.</summary>
    public bool Offered { get { using var offer = _js.Get<BeforeInstallPromptEvent?>(Kept); return offer is not null; } }

    /// <summary>This is the app's window, and not a tab.</summary>
    public bool Installed
    {
        get
        {
            using var own = _window!.MatchMedia("(display-mode: standalone)");
            return own.Matches;
        }
    }

    /// <summary>Just installed, from this tab.</summary>
    public bool Done { get; private set; }

    public bool OnWindows => Agent.Contains("Windows");
    public bool OnAPhoneOfApple => Agent.Contains("iPhone") || Agent.Contains("iPad") || OnAMac && _js.Get<int?>("navigator.maxTouchPoints") > 1;
    public bool InSafariOnAMac => OnAMac && !OnAPhoneOfApple && Agent.Contains("Version/");
    bool OnAMac => Agent.Contains("Macintosh");
    string Agent => _js.Get<string?>("navigator.userAgent") ?? "";

    public async Task AskAsync()
    {
        using var offer = _js.Get<BeforeInstallPromptEvent?>(Kept);
        if (offer is null) return;
        _js.Set<string?>(Kept, null); // it is good for one question
        Changed?.Invoke();
        await offer.Prompt();
    }

    /// <summary>Goes where the icon's menu says, in the window that is open already.</summary>
    public void Follow()
    {
        if (_opened is not null || _js.Get<LaunchQueue?>("launchQueue") is not { } queue) return;
        _opened = new ActionCallback<LaunchParams>(launch =>
        {
            using (launch)
                if (launch.TargetURL is { } address && address.IndexOf("#/", StringComparison.Ordinal) is > 0 and var at) _nav.Open(address[(at + 2)..]);
        });
        using (queue) queue.SetConsumer(_opened);
    }

    void OnOffer(BeforeInstallPromptEvent offer) => Changed?.Invoke();

    void OnInstalled()
    {
        Done = true;
        Changed?.Invoke();
    }

    public void Dispose()
    {
        if (_window is null) return;
        _window.OnBeforeInstallPrompt -= OnOffer;
        _window.OnAppInstalled -= OnInstalled;
        _window.Dispose();
        _opened?.Dispose();
    }
}
