using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace DesktopTranslator;

internal readonly record struct OverlayAnchor(Point Reference, Rectangle? Selection = null)
{
    private const int Gap = 14;

    internal static OverlayAnchor ForWindow(nint window, Point cursor)
    {
        if (NativeMethods.GetWindowRect(window, out var rect))
        {
            var bounds = Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom);
            if (!bounds.IsEmpty && !bounds.Contains(cursor))
                cursor = Center(bounds);
        }
        return new(cursor);
    }

    internal Point ScreenPoint => Selection is { } bounds && !bounds.Contains(Reference) ? Center(bounds) : Reference;

    internal Point Place(Rectangle area, Size size)
    {
        Point reference = ScreenPoint;
        var target = Selection is { } bounds
            ? Rectangle.Intersect(area, bounds)
            : Rectangle.Empty;
        if (target.Width <= 0 || target.Height <= 0)
            target = new Rectangle(reference, new Size(1, 1));

        int x = Math.Clamp(target.Left, area.Left, Math.Max(area.Left, area.Right - size.Width));
        int y = Math.Clamp(target.Top, area.Top, Math.Max(area.Top, area.Bottom - size.Height));

        if (target.Bottom + Gap + size.Height <= area.Bottom)
            return new(x, target.Bottom + Gap);
        if (target.Top - Gap - size.Height >= area.Top)
            return new(x, target.Top - Gap - size.Height);
        if (target.Right + Gap + size.Width <= area.Right)
            return new(target.Right + Gap, y);
        if (target.Left - Gap - size.Width >= area.Left)
            return new(target.Left - Gap - size.Width, y);

        // If the selection fills the work area, use the side with more vertical room.
        int edge = target.Top - area.Top >= area.Bottom - target.Bottom
            ? area.Top
            : Math.Max(area.Top, area.Bottom - size.Height);
        return new(x, edge);
    }

    private static Point Center(Rectangle bounds) =>
        new(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);
}

// Listen only while this non-activating popup is visible. Never consume a click:
// it must still reach the PDF, desktop, or other window underneath.
internal sealed class OverlayOutsideClick
{
    private readonly Dispatcher _dispatcher;
    private readonly Action _dismiss;
    private readonly HookProc _procedure;
    private nint _hook;
    private nint _window;
    private long _generation;
    private bool _dismissQueued;

    internal OverlayOutsideClick(Dispatcher dispatcher, Action dismiss)
    {
        _dispatcher = dispatcher;
        _dismiss = dismiss;
        _procedure = OnMouse;
    }

    internal bool Start(nint window)
    {
        if (window == 0)
            return false;
        _window = window;
        if (_hook == 0)
            _hook = SetWindowsHookEx(14, _procedure, GetModuleHandle(null), 0); // WH_MOUSE_LL
        return _hook != 0;
    }

    internal void Stop()
    {
        _window = 0;
        _generation++;
        _dismissQueued = false;
        if (_hook != 0)
        {
            UnhookWindowsHookEx(_hook);
            _hook = 0;
        }
    }

    private nint OnMouse(int code, nint message, nint data)
    {
        if (code == 0 && _window != 0 && !_dismissQueued && IsButtonDown(message))
        {
            // The first field of MSLLHOOKSTRUCT is a screen-coordinate POINT.
            var point = Marshal.PtrToStructure<Point>(data);
            if (!NativeMethods.IsInsideWindow(_window, point))
            {
                _dismissQueued = true;
                long generation = _generation;
                _dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
                {
                    if (_window == 0 || generation != _generation)
                        return;
                    _dismissQueued = false;
                    _dismiss();
                }));
            }
        }
        return CallNextHookEx(0, code, message, data);
    }

    internal static bool IsButtonDown(nint message) =>
        (int)message is 0x0201 or 0x0204 or 0x0207 or 0x020B; // Left, right, middle, X.

    private delegate nint HookProc(int code, nint message, nint data);

    [DllImport("user32.dll", EntryPoint = "SetWindowsHookExW", SetLastError = true)]
    private static extern nint SetWindowsHookEx(int type, HookProc callback, nint module, uint threadId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(nint hook);

    [DllImport("user32.dll")]
    private static extern nint CallNextHookEx(nint hook, int code, nint message, nint data);

    [DllImport("kernel32.dll", EntryPoint = "GetModuleHandleW", CharSet = CharSet.Unicode)]
    private static extern nint GetModuleHandle(string? moduleName);
}
