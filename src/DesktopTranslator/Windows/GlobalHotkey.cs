using System;
using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace DesktopTranslator;

internal sealed class GlobalHotkey : IDisposable
{
    internal const string ScreenshotShortcut = "Alt+Q";
    private const int Id = 1;
    private readonly HwndSource _source;
    private readonly Action _onPressed;

    internal GlobalHotkey(Action onPressed, uint virtualKey = NativeMethods.VirtualKeyT)
    {
        _onPressed = onPressed;
        _source = new HwndSource(new HwndSourceParameters("DesktopTranslator.Hotkey")
        {
            ParentWindow = new nint(-3), // HWND_MESSAGE
            WindowStyle = 0
        });
        _source.AddHook(OnMessage);
        Registered = NativeMethods.RegisterHotKey(
            _source.Handle, Id, NativeMethods.ModAlt | NativeMethods.ModNoRepeat, virtualKey);
        RegistrationError = Registered ? 0 : Marshal.GetLastWin32Error();
    }

    internal bool Registered { get; }
    internal int RegistrationError { get; }
    internal nint WindowHandle => _source.Handle;

    private nint OnMessage(nint handle, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == NativeMethods.WmHotkey && wParam == Id)
        {
            handled = true;
            _onPressed();
        }
        return 0;
    }

    public void Dispose()
    {
        if (Registered)
            NativeMethods.UnregisterHotKey(_source.Handle, Id);

        _source.RemoveHook(OnMessage);
        _source.Dispose();
    }
}
