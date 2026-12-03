using System.Drawing;
using System.Runtime.InteropServices;

namespace DesktopTranslator;

internal static class NativeMethods
{
    internal const int WmHotkey = 0x0312;
    internal const int WmMouseActivate = 0x0021;
    internal const int MaNoActivate = 3;
    internal const uint ModAlt = 0x0001;
    internal const uint ModNoRepeat = 0x4000;
    internal const uint VirtualKeyT = 0x54;
    internal const uint VirtualKeyQ = 0x51;
    internal const uint PositionWithoutActivation = 0x0015;

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool RegisterHotKey(nint window, int id, uint modifiers, uint key);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool UnregisterHotKey(nint window, int id);

    [DllImport("user32.dll")]
    internal static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    internal static extern uint GetWindowThreadProcessId(nint window, out uint processId);

    [DllImport("user32.dll")]
    private static extern nint WindowFromPoint(Point point);

    [DllImport("user32.dll")]
    private static extern nint GetAncestor(nint window, uint flags);

    internal static bool IsInsideWindow(nint window, Point point) => IsInWindow(window, WindowFromPoint(point));

    internal static bool IsInWindow(nint root, nint window) =>
        window != 0 && (window == root || GetAncestor(window, 2) == root);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetWindowRect(nint window, out WindowRect rect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);

    [StructLayout(LayoutKind.Sequential)]
    internal struct WindowRect
    {
        internal int Left;
        internal int Top;
        internal int Right;
        internal int Bottom;
    }
}
