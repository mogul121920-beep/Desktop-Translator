using System;
using System.Windows;
using System.Windows.Interop;
using Forms = System.Windows.Forms;
using Size = System.Drawing.Size;

namespace DesktopTranslator;

public partial class OverlayWindow : Window
{
    private readonly Action _dismiss;
    private readonly Action _openPaste;
    private readonly OverlayOutsideClick _outsideClick;
    private Action? _action;

    internal OverlayWindow(Action dismiss, Action openPaste)
    {
        _dismiss = dismiss;
        _openPaste = openPaste;
        InitializeComponent();
        _outsideClick = new OverlayOutsideClick(Dispatcher, _dismiss);
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible)
                _outsideClick.Start(new WindowInteropHelper(this).Handle);
            else
                _outsideClick.Stop();
        };
        Closed += (_, _) => _outsideClick.Stop();
    }

    internal void SetSource(string original)
    {
        SourceText.Text = original.Trim();
        SourcePreview.Visibility = Visibility.Visible;
    }

    internal void ShowStatus(OverlayAnchor anchor, string title, string message, string? actionLabel = null, Action? action = null)
    {
        Heading.Text = title;
        Result.Text = "";
        Result.Visibility = Visibility.Collapsed;
        Status.Text = message;
        Status.Visibility = Visibility.Visible;
        SetAction(actionLabel, action);
        Place(anchor);
    }

    internal void ShowTranslation(OverlayAnchor anchor, string translation)
    {
        Heading.Text = "译文";
        Result.Text = translation;
        Result.Visibility = Visibility.Visible;
        Status.Text = "";
        Status.Visibility = Visibility.Collapsed;
        SetAction("复制译文", () =>
        {
            Status.Text = App.CopyTranslation(Result.Text) ? "已复制译文。" : "剪贴板正忙，请重试。";
            Status.Visibility = Visibility.Visible;
            Place(anchor);
        });
        Place(anchor);
    }

    private void SetAction(string? label, Action? action)
    {
        _action = action;
        ActionButton.Content = label;
        ActionButton.Visibility = action is null ? Visibility.Collapsed : Visibility.Visible;
    }

    internal void Reset()
    {
        Hide();
        SetAction(null, null);
        SourceText.Text = "";
        SourcePreview.Visibility = Visibility.Collapsed;
        Result.Text = "";
        Status.Text = "";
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

    private void Place(OverlayAnchor anchor)
    {
        var interop = new WindowInteropHelper(this);
        var reference = anchor.ScreenPoint;
        if (!IsVisible)
        {
            nint initial = interop.EnsureHandle();
            NativeMethods.SetWindowPos(initial, 0, reference.X, reference.Y, 0, 0, NativeMethods.PositionWithoutActivation);
            Show();
        }

        UpdateLayout();
        nint window = interop.Handle;
        if (!NativeMethods.GetWindowRect(window, out var rect))
            return;

        var area = Forms.Screen.FromPoint(reference).WorkingArea;
        var size = new Size(rect.Right - rect.Left, rect.Bottom - rect.Top);
        var position = anchor.Place(area, size);
        NativeMethods.SetWindowPos(window, 0, position.X, position.Y, 0, 0, NativeMethods.PositionWithoutActivation);
    }

    private void OnDismiss(object sender, RoutedEventArgs e) => _dismiss();
    private void OnAction(object sender, RoutedEventArgs e) => _action?.Invoke();
    private void OnManualPaste(object sender, RoutedEventArgs e) => _openPaste();
}
