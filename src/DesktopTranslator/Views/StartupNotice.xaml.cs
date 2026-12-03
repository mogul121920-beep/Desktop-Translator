using System;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace DesktopTranslator;

internal partial class StartupNotice : Window
{
    private readonly DispatcherTimer _dismiss = new() { Interval = TimeSpan.FromSeconds(1) };

    private StartupNotice()
    {
        InitializeComponent();
        _dismiss.Tick += (_, _) =>
        {
            _dismiss.Stop();
            Close();
        };
        Closed += (_, _) => _dismiss.Stop();
    }

    internal static void ShowOnce()
    {
        var notice = new StartupNotice();
        var area = Forms.Screen.FromPoint(Forms.Cursor.Position).WorkingArea;
        var handle = new WindowInteropHelper(notice).EnsureHandle();

        // Position the hidden window on the target monitor before reading its DPI.
        NativeMethods.SetWindowPos(handle, 0, area.Left, area.Top, 0, 0, NativeMethods.PositionWithoutActivation);
        var dpi = VisualTreeHelper.GetDpi(notice);
        int x = Math.Max(area.Left, area.Right - (int)Math.Ceiling((notice.Width + 16) * dpi.DpiScaleX));
        int y = Math.Max(area.Top, area.Bottom - (int)Math.Ceiling((notice.Height + 16) * dpi.DpiScaleY));
        NativeMethods.SetWindowPos(handle, 0, x, y, 0, 0, NativeMethods.PositionWithoutActivation);
        notice.Show();
    }

    protected override void OnContentRendered(EventArgs e)
    {
        base.OnContentRendered(e);
        _dismiss.Start();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        (PresentationSource.FromVisual(this) as HwndSource)?.AddHook(OnNativeMessage);
    }

    private static nint OnNativeMessage(nint handle, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == NativeMethods.WmMouseActivate)
        {
            handled = true;
            return NativeMethods.MaNoActivate;
        }
        return 0;
    }
}
