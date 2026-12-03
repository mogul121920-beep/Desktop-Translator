using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Shapes = System.Windows.Shapes;
using ScreenPoint = System.Drawing.Point;
using ScreenRect = System.Drawing.Rectangle;

namespace DesktopTranslator;

internal sealed class ScreenshotRegionPicker : Window
{
    private readonly ScreenRect _monitor;
    private readonly Canvas _surface = new() { Background = new SolidColorBrush(Color.FromArgb(32, 0, 0, 0)) };
    private readonly Shapes.Rectangle _outline = new()
    {
        Stroke = Brushes.DeepSkyBlue, StrokeThickness = 2,
        Fill = new SolidColorBrush(Color.FromArgb(20, 0, 180, 255)), IsHitTestVisible = false,
        Visibility = Visibility.Collapsed
    };
    private Point? _start;
    internal ScreenRect? Region { get; private set; }

    internal ScreenshotRegionPicker(ScreenRect monitor)
    {
        _monitor = monitor;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.Manual;
        ShowInTaskbar = false;
        Topmost = true;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Cursor = Cursors.Cross;
        Width = Height = 200;
        Content = _surface;
        _surface.Children.Add(_outline);
        var tip = new Border
        {
            Background = Brushes.Black, CornerRadius = new CornerRadius(5), Padding = new Thickness(10),
            IsHitTestVisible = false,
            Child = new TextBlock { Foreground = Brushes.White, Text = "拖动框选英文 · Esc 取消" }
        };
        Canvas.SetLeft(tip, 18);
        Canvas.SetTop(tip, 18);
        _surface.Children.Add(tip);
        _surface.MouseLeftButtonDown += StartDrag;
        _surface.MouseMove += UpdateDrag;
        _surface.MouseLeftButtonUp += FinishDrag;
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Close(); } };
        PreviewMouseRightButtonDown += (_, e) => { e.Handled = true; Close(); };
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        NativeMethods.SetWindowPos(new WindowInteropHelper(this).Handle, 0,
            _monitor.X, _monitor.Y, _monitor.Width, _monitor.Height, 0x0014); // no z-order change or activation
    }

    private void StartDrag(object sender, MouseButtonEventArgs e)
    {
        _start = e.GetPosition(_surface);
        _surface.CaptureMouse();
        e.Handled = true;
    }

    private void UpdateDrag(object sender, MouseEventArgs e)
    {
        if (_start is not { } start || e.LeftButton != MouseButtonState.Pressed)
            return;
        var end = e.GetPosition(_surface);
        Canvas.SetLeft(_outline, Math.Min(start.X, end.X));
        Canvas.SetTop(_outline, Math.Min(start.Y, end.Y));
        _outline.Width = Math.Abs(end.X - start.X);
        _outline.Height = Math.Abs(end.Y - start.Y);
        _outline.Visibility = Visibility.Visible;
    }

    private void FinishDrag(object sender, MouseButtonEventArgs e)
    {
        if (_start is not { } start)
            return;
        e.Handled = true;
        _start = null;
        _surface.ReleaseMouseCapture();
        ScreenRect region = GetRegion(_surface.PointToScreen(start), _surface.PointToScreen(e.GetPosition(_surface)), _monitor);
        if (region.Width < 10 || region.Height < 8)
        {
            _outline.Visibility = Visibility.Collapsed;
            return;
        }
        Region = region;
        Close();
    }

    internal static ScreenRect GetRegion(Point a, Point b, ScreenRect monitor) => ScreenRect.Intersect(monitor,
        ScreenRect.FromLTRB((int)Math.Floor(Math.Min(a.X, b.X)), (int)Math.Floor(Math.Min(a.Y, b.Y)),
            (int)Math.Ceiling(Math.Max(a.X, b.X)), (int)Math.Ceiling(Math.Max(a.Y, b.Y))));

    internal static BitmapSource Capture(ScreenRect region)
    {
        if ((long)region.Width * region.Height > 24_000_000)
            throw new TranslationException("截图太大，请只框选要翻译的英文区域。");

        DwmFlush();
        using var bitmap = new System.Drawing.Bitmap(region.Width, region.Height);
        using (var graphics = System.Drawing.Graphics.FromImage(bitmap))
            graphics.CopyFromScreen(region.Location, ScreenPoint.Empty, region.Size);
        using var memory = new MemoryStream();
        bitmap.Save(memory, System.Drawing.Imaging.ImageFormat.Png);
        memory.Position = 0;
        return BitmapFrame.Create(memory, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmFlush();
}
