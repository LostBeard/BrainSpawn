using System.ComponentModel;
using System.Runtime.InteropServices;

namespace BrainSpawn.Desktop.Windows;

/// <summary>One line of the tray menu. An empty text is a separator.</summary>
sealed record TrayItem(string Text, Action? Chosen = null);

/// <summary>
/// The tray icon with its menu, and the hidden window behind it, which also carries work from other threads to the main thread (Post).
/// Lives on the thread that made it, which must run a message loop.
/// </summary>
sealed unsafe partial class TrayIcon : IDisposable
{
    const uint TrayMessage = 0x8001, WorkMessage = 0x8002; // WM_APP + n
    const uint LeftUp = 0x0202, RightUp = 0x0205, ContextMenu = 0x007B, NoticeClicked = 0x0405;
    const string ClassName = "BrainSpawnTray";

    [StructLayout(LayoutKind.Sequential)]
    struct WindowClass { public uint Size, Style; public delegate* unmanaged<nint, uint, nint, nint, nint> Procedure; public int ClassExtra, WindowExtra; public nint Instance, Icon, Cursor, Background; public char* Menu; public char* Name; public nint SmallIcon; }

    [StructLayout(LayoutKind.Sequential)]
    struct NotifyIcon { public uint Size; public nint Window; public uint Id, Flags, CallbackMessage; public nint Icon; public fixed char Tip[128]; public uint State, StateMask; public fixed char Info[256]; public uint Version; public fixed char InfoTitle[64]; public uint InfoFlags; public Guid Item; public nint BalloonIcon; }

    [StructLayout(LayoutKind.Sequential)] struct Point { public int X, Y; }

    [LibraryImport("user32.dll", SetLastError = true)] private static partial ushort RegisterClassExW(in WindowClass windowClass);
    [LibraryImport("user32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateWindowExW(uint extended, string className, string title, uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint parameter);
    [LibraryImport("user32.dll")] private static partial nint DefWindowProcW(nint window, uint message, nint w, nint l);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool DestroyWindow(nint window);
    [LibraryImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool PostMessageW(nint window, uint message, nint w, nint l);
    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)] private static partial uint RegisterWindowMessageW(string name);
    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)] private static partial nint LoadImageW(nint instance, string name, uint type, int width, int height, uint flags);
    [LibraryImport("user32.dll")] private static partial int GetSystemMetrics(int index);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool DestroyIcon(nint icon);
    [LibraryImport("user32.dll")] private static partial nint CreatePopupMenu();
    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool AppendMenuW(nint menu, uint flags, nint id, string? text);
    [LibraryImport("user32.dll")] private static partial int TrackPopupMenuEx(nint menu, uint flags, int x, int y, nint window, nint parameters);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool DestroyMenu(nint menu);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetCursorPos(out Point point);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool SetForegroundWindow(nint window);
    [LibraryImport("shell32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool Shell_NotifyIconW(uint action, in NotifyIcon icon);
    [LibraryImport("kernel32.dll")] private static partial nint GetModuleHandleW(nint name);

    static TrayIcon? _current; // the window procedure is static, and a process has one tray icon

    readonly Queue<Action> _work = new();
    readonly Func<IReadOnlyList<TrayItem>> _menu;
    readonly Action _open;
    readonly string _tip;
    readonly nint _window, _icon;
    readonly uint _explorerStarted;
    Action? _noticed;

    public TrayIcon(string iconFile, string tip, Action open, Func<IReadOnlyList<TrayItem>> menu)
    {
        (_tip, _open, _menu) = (tip, open, menu);
        _current = this;
        var instance = GetModuleHandleW(0);
        fixed (char* name = ClassName)
        {
            var windowClass = new WindowClass { Size = (uint)sizeof(WindowClass), Procedure = &Procedure, Instance = instance, Name = name };
            if (RegisterClassExW(windowClass) == 0) throw new Win32Exception();
        }
        _window = CreateWindowExW(0, ClassName, "BrainSpawn", 0, 0, 0, 0, 0, 0, 0, instance, 0);
        if (_window == 0) throw new Win32Exception();
        _icon = LoadImageW(0, iconFile, 1 /* IMAGE_ICON */, GetSystemMetrics(49), GetSystemMetrics(50), 0x10 /* LR_LOADFROMFILE */);
        _explorerStarted = RegisterWindowMessageW("TaskbarCreated");
        Show();
    }

    /// <summary>True when Windows took the icon. It has no taskbar while Explorer is restarting; the icon is added again when it is back.</summary>
    public bool Visible { get; private set; }

    /// <summary>Runs the action on the main thread. May be called from any thread.</summary>
    public void Post(Action action)
    {
        lock (_work) _work.Enqueue(action);
        PostMessageW(_window, WorkMessage, 0, 0);
    }

    void Show() => Visible = Shell_NotifyIconW(0 /* NIM_ADD */, Describe());

    /// <summary>A notice of Windows. On the main thread only.</summary>
    /// <param name="clicked">The user has clicked it.</param>
    /// <returns>Whether Windows took it. Whether it shows it is up to the user's settings.</returns>
    public bool Notify(string title, string text, Action clicked)
    {
        _noticed = clicked;
        var icon = Describe();
        icon.Flags |= 0x10; // NIF_INFO
        title.AsSpan(0, Math.Min(title.Length, 63)).CopyTo(new Span<char>(icon.InfoTitle, 64));
        text.AsSpan(0, Math.Min(text.Length, 255)).CopyTo(new Span<char>(icon.Info, 256));
        return Shell_NotifyIconW(1 /* NIM_MODIFY */, icon);
    }

    NotifyIcon Describe()
    {
        var icon = new NotifyIcon { Size = (uint)sizeof(NotifyIcon), Window = _window, Id = 1, Flags = 1 | 2 | 4 /* message, icon, tip */, CallbackMessage = TrayMessage, Icon = _icon };
        _tip.AsSpan(0, Math.Min(_tip.Length, 127)).CopyTo(new Span<char>(icon.Tip, 128));
        return icon;
    }

    [UnmanagedCallersOnly]
    static nint Procedure(nint window, uint message, nint w, nint l)
    {
        // Nothing may be thrown into Windows.
        try { if (_current is { } tray && tray.Handle(message, l)) return 0; }
        catch (Exception ex) { DesktopLog.Write("tray: " + ex); }
        return DefWindowProcW(window, message, w, l);
    }

    bool Handle(uint message, nint l)
    {
        if (message == TrayMessage)
        {
            var mouse = (uint)l & 0xFFFF;
            if (mouse == LeftUp) _open();
            else if (mouse == NoticeClicked) _noticed?.Invoke();
            else if (mouse is RightUp or ContextMenu) ShowMenu();
            return true;
        }
        if (message == WorkMessage)
        {
            while (true)
            {
                Action? action;
                lock (_work) if (!_work.TryDequeue(out action)) return true;
                action();
            }
        }
        if (message == _explorerStarted && _explorerStarted != 0) { Show(); return true; }
        return false;
    }

    void ShowMenu()
    {
        var items = _menu();
        var menu = CreatePopupMenu();
        try
        {
            for (var i = 0; i < items.Count; i++)
                AppendMenuW(menu, items[i].Text.Length == 0 ? 0x800u /* separator */ : items[i].Chosen is null ? 1u /* grey */ : 0u, i + 1, items[i].Text);
            GetCursorPos(out var at);
            SetForegroundWindow(_window); // without this the menu stays open when the user clicks elsewhere
            var chosen = TrackPopupMenuEx(menu, 0x100 /* return the choice */ | 0x2, at.X, at.Y, _window, 0);
            if (chosen > 0) items[chosen - 1].Chosen?.Invoke();
        }
        finally { DestroyMenu(menu); }
    }

    public void Dispose()
    {
        Shell_NotifyIconW(2 /* NIM_DELETE */, Describe());
        DestroyWindow(_window);
        if (_icon != 0) DestroyIcon(_icon);
        _current = null;
    }
}
