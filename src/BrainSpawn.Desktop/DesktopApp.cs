using System.Diagnostics;
using System.Reflection;
using BrainSpawn.Desktop.Windows;
using BrainSpawn.Brain;
using BrainSpawn.Hive;
using BrainSpawn.Server;
using Photino.NET;

namespace BrainSpawn.Desktop;

/// <summary>
/// The running desktop app: the server, the tray icon and at most one window. The window is only a view: closing it frees all of its memory,
/// and the server and the tray icon stay until Quit (or end with it, when the user turned "keep running" off).
/// </summary>
sealed class DesktopApp : IDesktopHost, IDisposable
{
    readonly DataFolder _data;
    readonly SingleInstance _instance;
    readonly Updater _updater = new();
    readonly CancellationTokenSource _stop = new();
    TrayIcon? _tray;
    AppServer? _server;
    ModelsHost? _models;
    AssistantsHost? _assistants;
    TaskDesk? _tasks;
    HiveHome? _hive;
    ApiHost? _api;
    Workshop? _workshop;
    School? _school;
    PhotinoWindow? _window;
    bool _wanted, _quit, _restart;

    public DesktopApp(DataFolder data, SingleInstance instance) => (_data, _instance) = (data, instance);

    string Version => _updater.Version ?? Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0];

    /// <summary>The first time this starts the graphics drivers, to name the chips. So it is only for the settings page.</summary>
    public DesktopState State => new(
        Version,
        _updater.Installed, Autostart.Enabled, _data.Settings.CloseToTray, _data.Settings.AutoUpdate, _updater.State, _api!.State, _data.Settings.LongestChat, _models!.State, _data.Settings.OtherModels, _models.Chip, _data.Path, OperatingSystem.IsWindows() && ClaudeCode.Find() is not null, _data.Settings.KeepReadChats);

    public void Run(bool openWindow)
    {
        NativeBrain.KeepCompiled(Path.Combine(_data.Path, "compiled"));
        _models = new ModelsHost(_data, DesktopLog.Write, Environment.GetEnvironmentVariable("BRAINSPAWN_DEVICE"));
        _assistants = new AssistantsHost(_data.Path, DesktopLog.Write) { Code = new CodeProcess(Environment.ProcessPath!, Path.Combine(AppContext.BaseDirectory, "web", "python", BrainSpawn.Brain.Python.PythonPack.File), Path.Combine(_data.Path, "compiled")) };
        _workshop = new Workshop(_models.Brain, Path.Combine(_data.Path, "library"), DesktopLog.Write);
        _hive = HiveHost.Create(_data, _models.Brain, DesktopLog.Write, Environment.GetEnvironmentVariable("BRAINSPAWN_HUB"), _assistants, _workshop);
        _workshop.Elsewhere = _hive.MakerOn;
        _school = new School(_models.Brain, Path.Combine(_data.Path, "lessons"), DesktopLog.Write);
        _school.OpenAsync().GetAwaiter().GetResult();
        _api = new ApiHost(_models.Brain, _data, DesktopLog.Write, _hive);
        _tasks = HiveHost.TasksOf(_data, _models.Brain, DesktopLog.Write, _assistants, _workshop);
        _server = AppServer.StartAsync(Path.Combine(AppContext.BaseDirectory, "web"), _data, this, () => DesktopLog.Write("the window opened the app"), _models.Brain, _hive, _assistants, _workshop, _school, _tasks).GetAwaiter().GetResult();
        _tasks.Done += (task, _) => _tray?.Post(() => Tell(task)); // there is no icon on other systems: the sidebar says it
        _tasks.Start();
        _ = Task.Run(_api.ApplyAsync); // after the window's server, which must keep its port: the browser engine finds the chats by it
        if (Autostart.Enabled) Autostart.Enabled = true; // the program may have moved since it was turned on
        _ = _updater.WatchAsync(() => _data.Settings.AutoUpdate, _stop.Token);
        DesktopLog.Write($"started {Version}, installed: {_updater.Installed}, window: {openWindow}");

        if (!OperatingSystem.IsWindows()) { RunWindow(); return; } // no tray icon there yet: the app is its window

        _tray = new TrayIcon(IconFile, "BrainSpawn", Open, Menu);
        DesktopLog.Write($"tray icon shown: {_tray.Visible}");
        _instance.Listen(show: () => _tray.Post(Open), quit: () => _tray.Post(Quit));
        _wanted = openWindow;
        while (!_quit)
        {
            if (_wanted)
            {
                _wanted = false;
                RunWindow();
                if (!_data.Settings.CloseToTray) break;
            }
            else MessageLoop.RunUntil(() => _wanted || _quit);
        }
        DesktopLog.Write("ended" + (_restart ? " to start again" : ""));
    }

    static string IconFile => Path.Combine(AppContext.BaseDirectory, "app.ico");

    /// <summary>Shows a window and serves it until it is closed.</summary>
    void RunWindow()
    {
        _window = new PhotinoWindow()
            .SetLogVerbosity(0)
            .SetTitle("BrainSpawn")
            .SetNotificationsEnabled(false) // Photino would add a Start menu shortcut of its own for them
            .SetTemporaryFilesPath(Path.Combine(_data.Path, "webview"))
            .SetUseOsDefaultSize(false)
            .SetSize(WindowSize.Width, WindowSize.Height)
            .SetMinSize(380, 480)
            .Center();
        if (OperatingSystem.IsWindows()) _window.RegisterWindowCreatedHandler((_, _) => FitToScreen());
        if (OperatingSystem.IsWindows()) _window.SetIconFile(IconFile);
        // For the tests, which look into the window. WebView2 has a variable of its own for this, but it had no effect on GitHub's Windows machines.
        if (Environment.GetEnvironmentVariable("BRAINSPAWN_BROWSER_ARGUMENTS") is { Length: > 0 } browser) _window.SetBrowserControlInitParameters(browser);
        _window.Load(new Uri(_server!.WindowAddress + _page));
        _page = "";
        _window.WaitForClose(); // serves the first window of the process; later ones are only created here
        if (OperatingSystem.IsWindows())
        {
            var handle = _window.WindowHandle;
            MessageLoop.RunUntil(() => !MessageLoop.Exists(handle));
        }
        _window = null;
    }

    /// <summary>Windows counts in the points of the screen. With a scale of 125 % the page would get a fifth less than it is made for. How large the scale is can be asked once the window is there.</summary>
    void FitToScreen()
    {
        if (_window is not { } window) return;
        try
        {
            var middle = new System.Drawing.Point(window.Left + window.Width / 2, window.Top + window.Height / 2);
            var free = (window.Monitors.Where(m => m.MonitorArea.Contains(middle)).Select(m => (System.Drawing.Rectangle?)m.WorkArea).FirstOrDefault() ?? window.MainMonitor.WorkArea);
            var place = WindowSize.On(free, window.ScreenDpi);
            window.SetSize(place.Width, place.Height).SetLeft(place.Left).SetTop(place.Top);
            DesktopLog.Write($"the window is {place.Width} x {place.Height}, the screen has {free.Width} x {free.Height} free at {window.ScreenDpi / 96.0:P0}");
        }
        catch (Exception ex) { DesktopLog.Write("the window keeps its size: " + ex.Message); }
    }

    string _page = ""; // where the next window begins: what follows the "#" stays when the address leads on

    /// <summary>A task has a result. With a window open its sidebar says so. Only the name is shown: others may see the screen.</summary>
    void Tell(ScheduledTask task)
    {
        if (_window is not null) return;
        var shown = _tray!.Notify(task.Name, "Your scheduled task has a new result. Click to read it.", () =>
        {
            if (_window is null) _page = "#/scheduled/" + task.Id;
            Open();
        });
        DesktopLog.Write($"scheduled tasks: a notice was {(shown ? "" : "not ")}given to Windows");
    }

    void Open()
    {
        if (_window is not { } window) { _wanted = true; return; }
        if (window.Minimized) window.SetMinimized(false);
        window.SetTopMost(true).SetTopMost(false); // to the front, also from behind other programs
    }

    IReadOnlyList<TrayItem> Menu() =>
    [
        new("Open BrainSpawn", Open),
        new(""),
        _updater.State.Status == "ready" ? new($"Restart to update to {_updater.State.Version}", () => Restart()) : new("Check for updates", _updater.Installed ? CheckForUpdates : null),
        new(""),
        new("Quit", Quit),
    ];

    void Quit()
    {
        _quit = true;
        _window?.Close();
    }

    public async Task ChangeAsync(DesktopChange change)
    {
        if (change.StartWithWindows is { } start) Autostart.Enabled = start;
        if (change.ModelsFolder is { } folder) await _models!.MoveAsync(folder);
        if (change.OwnFolder is { } own) _models!.UseFolder(own);
        if (change with { StartWithWindows = null, ModelsFolder = null, OwnFolder = null } == new DesktopChange()) return;
        _data.Change(s =>
        {
            s.CloseToTray = change.CloseToTray ?? s.CloseToTray;
            s.AutoUpdate = change.AutoUpdate ?? s.AutoUpdate;
            s.Api = change.Api ?? s.Api;
            s.ApiPort = change.ApiPort ?? s.ApiPort;
            s.ApiNetwork = change.ApiNetwork ?? s.ApiNetwork;
            s.ApiHive = change.ApiHive ?? s.ApiHive;
            s.LongestChat = change.LongestChat ?? s.LongestChat;
            s.KeepReadChats = change.KeepReadChats ?? s.KeepReadChats;
            s.OtherModels = change.OtherModels ?? s.OtherModels;
            s.Chip = change.Chip is { } chip ? (chip.Length > 0 ? chip : null) : s.Chip;
        });
        (_models!.Brain.ChosenChip, _models.Brain.LongestChat, _models.Brain.UseOthers) = (_data.Settings.Chip, _data.Settings.LongestChat, _data.Settings.OtherModels);
        if (change.Api is not null || change.ApiPort is not null || change.ApiNetwork is not null) await _api!.ApplyAsync();
    }

    public string AddKey(string? name) => _api!.Keys.Add(name);
    public bool RemoveKey(string start) => _api!.Keys.Remove(start);
    public bool LimitKey(KeyLimit limit) => _api!.Keys.SetLimit(limit.Start, limit.Tokens, limit.Per);

    public void BrowseForModels() => Browse("Where should BrainSpawn keep its models?", _models!.Brain.Folder, folder => _ = _models.MoveAsync(folder));
    public void BrowseForOwn() => Browse("Which folder contains your model files?", _models!.Brain.OwnFolder is { } own && Directory.Exists(own) ? own : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), folder => _models.UseFolder(folder));

    public void StartClaudeCode(string model, int chat) => Browse("Which folder should Claude Code work in?", Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), folder =>
    {
        if (ClaudeCode.Find() is not { } program || _api!.State.Address is not { } address) return;
        try { Process.Start(ClaudeCode.Command(program, folder, address, model, chat))?.Dispose(); }
        catch (Exception ex) { DesktopLog.Write($"Claude Code could not be started: {ex.Message}"); }
    });

    void Browse(string question, string from, Action<string> then)
    {
        if (_window is not { } window) return;
        window.Invoke(() => { if (window.ShowOpenFolder(question, from) is [{ Length: > 0 } folder, ..]) then(folder); });
    }

    public void CheckForUpdates() => _ = Task.Run(_updater.CheckAsync);

    public bool Restart()
    {
        if (_restart) return true;
        if (!(_updater.State.Status == "ready" && _updater.InstallAfterExit([])))
        {
            var next = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = OperatingSystem.IsWindows() }; // so that it inherits nothing that this one has open
            next.ArgumentList.Add($"--after={Environment.ProcessId}");
            if (_window is null) next.ArgumentList.Add("--tray");
            Process.Start(next)?.Dispose();
        }
        _restart = true;
        if (_tray is { } tray) tray.Post(Quit); else _window?.Invoke(Quit);
        return true;
    }

    public void ShowLibrary()
    {
        Directory.CreateDirectory(_workshop!.Folder);
        Process.Start(new ProcessStartInfo(_workshop.Folder) { UseShellExecute = true })?.Dispose();
    }

    public void OpenLink(Uri address)
    {
        Process.Start(new ProcessStartInfo(address.AbsoluteUri) { UseShellExecute = true })?.Dispose();
        DesktopLog.Write($"opened {address.Host} in the browser");
    }

    public void Dispose()
    {
        _stop.Cancel();
        _tray?.Dispose();
        _server?.DisposeAsync().AsTask().GetAwaiter().GetResult();
        _api?.DisposeAsync().AsTask().GetAwaiter().GetResult();
        _tasks?.DisposeAsync().AsTask().GetAwaiter().GetResult();
        _hive?.DisposeAsync().AsTask().GetAwaiter().GetResult();
        _assistants?.DisposeAsync().AsTask().GetAwaiter().GetResult();
        _workshop?.DisposeAsync().AsTask().GetAwaiter().GetResult(); // it speaks with the models
        _school?.DisposeAsync().AsTask().GetAwaiter().GetResult(); // and so does this
        _models?.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }
}
