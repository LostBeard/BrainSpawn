using System.Runtime.InteropServices;

namespace BrainSpawn.Desktop.Windows;

/// <summary>
/// The Win32 message loop of the main thread. Photino runs one only for the first window of a process: a window made after that one closed
/// is created, but nothing serves it. BrainSpawn's windows come and go while the tray icon stays, so it needs its own.
/// </summary>
static partial class MessageLoop
{
    [StructLayout(LayoutKind.Sequential)]
    struct Message { public nint Window; public uint Id; public nint W, L; public uint Time; public int X, Y; public uint Private; }

    [LibraryImport("user32.dll")] private static partial int GetMessageW(out Message message, nint window, uint min, uint max);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool TranslateMessage(in Message message);
    [LibraryImport("user32.dll")] private static partial nint DispatchMessageW(in Message message);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool IsWindow(nint window);

    /// <summary>Serves messages until the condition holds. It is looked at after every message, so whoever changes it must also send one.</summary>
    public static void RunUntil(Func<bool> done)
    {
        while (!done())
        {
            var result = GetMessageW(out var message, 0, 0, 0);
            if (result < 0) throw new System.ComponentModel.Win32Exception();
            if (result == 0) continue; // WM_QUIT from a window that closed: BrainSpawn decides itself when it ends
            TranslateMessage(message);
            DispatchMessageW(message);
        }
    }

    public static bool Exists(nint window) => IsWindow(window);
}
