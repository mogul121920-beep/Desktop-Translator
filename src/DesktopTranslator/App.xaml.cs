using System;
using System.ComponentModel;
using System.Drawing;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Forms = System.Windows.Forms;
using Point = System.Drawing.Point;

namespace DesktopTranslator;

public partial class App : Application
{
    private readonly HttpClient _httpClient = new(new HttpClientHandler { AllowAutoRedirect = false });
    private readonly SelectionCapture _selection = new();
    private Mutex? _instance;
    private bool _ownsInstance;
    private Forms.NotifyIcon? _tray;
    private Icon? _trayIcon;
    private GlobalHotkey? _hotkey;
    private GlobalHotkey? _ocrHotkey;
    private bool _pickingScreenshot;
    private OverlayWindow? _overlay;
    private PasteWindow? _paste;
    private SettingsWindow? _settings;
    private CancellationTokenSource? _activeRequest;
    private CancellationTokenSource? _overlayRequest;
    private bool _exiting;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _instance = new Mutex(true, @"Local\DesktopTranslator.Desktop", out _ownsInstance);
        if (!_ownsInstance)
        {
            MessageBox.Show("桌面翻译已在系统托盘运行。", "桌面翻译");
            Shutdown();
            return;
        }

        _overlay = new OverlayWindow(DismissOverlay, OpenPaste);
        CreateTray();
        _hotkey = new GlobalHotkey(OnHotkey);
        _ocrHotkey = new GlobalHotkey(OnScreenshotHotkey, NativeMethods.VirtualKeyQ);
        string version = typeof(App).Assembly.GetName().Version!.ToString(3);
        _tray!.Text = _hotkey.Registered ? $"桌面翻译 v{version}（Alt+T）" : $"桌面翻译 v{version}（热键未启用）";
        if (!_hotkey.Registered)
        {
            string title = _hotkey.RegistrationError == 1409 ? "Alt+T已被占用" : "Alt+T注册失败";
            _tray.ShowBalloonTip(3500, title, "可使用托盘菜单中的「手动粘贴」。", Forms.ToolTipIcon.Info);
        }

        if (!_ocrHotkey.Registered)
        {
            string title = _ocrHotkey.RegistrationError == 1409 ? $"{GlobalHotkey.ScreenshotShortcut} 已被占用" : $"{GlobalHotkey.ScreenshotShortcut} 注册失败";
            _tray.ShowBalloonTip(3500, title, "可从托盘选择「框选截图」。", Forms.ToolTipIcon.Info);
        }

        if (!TryReadKey(out _, out _))
            OpenSettings();

        StartupNotice.ShowOnce();
    }

    private void CreateTray()
    {
        _trayIcon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!) ?? (Icon)SystemIcons.Application.Clone();

        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("手动粘贴", null, (_, _) => OpenPaste());
        menu.Items.Add($"框选截图（{GlobalHotkey.ScreenshotShortcut}）", null, (_, _) => OnScreenshotHotkey());
        menu.Items.Add("识别剪贴板截图", null, async (_, _) =>
        {
            OpenPaste();
            await _paste!.RecognizeClipboardAsync();
        });
        menu.Items.Add("DeepSeek设置", null, (_, _) => OpenSettings());
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("退出", null, async (_, _) => await ExitTrayAsync());

        _tray = new Forms.NotifyIcon { Icon = _trayIcon, ContextMenuStrip = menu, Visible = true };
        _tray.DoubleClick += (_, _) => OpenPaste();
    }

    private async void OnScreenshotHotkey()
    {
        if (_exiting || _paste?.NotifyIfScreenshotBusy() == true || _pickingScreenshot)
            return;

        _pickingScreenshot = true;
        try
        {
            DismissOverlay();
            var picker = new ScreenshotRegionPicker(Forms.Screen.FromPoint(Forms.Cursor.Position).Bounds);
            picker.ShowDialog();
            if (picker.Region is not { } region || _exiting)
                return;

            // Let the desktop redraw after removing the translucent picker.
            await Task.Delay(70);
            if (_exiting)
                return;
            var image = ScreenshotRegionPicker.Capture(region);
            OpenPaste();
            await _paste!.RecognizeImageAsync(() => image);
        }
        catch (Exception error) when (error is ExternalException or TranslationException)
        {
            string message = error is TranslationException ? error.Message : "暂时无法截图，请重试。";
            _tray?.ShowBalloonTip(3500, "截图未完成", message, Forms.ToolTipIcon.Info);
        }
        finally
        {
            _pickingScreenshot = false;
        }
    }

    private async void OnHotkey()
    {
        if (_exiting)
            return;

        nint foreground = NativeMethods.GetForegroundWindow();
        NativeMethods.GetWindowThreadProcessId(foreground, out uint process);
        if (process != Environment.ProcessId)
            await TranslateInOverlayAsync(foreground, Forms.Cursor.Position);
    }

    private async Task TranslateInOverlayAsync(
        nint foreground, Point cursor, string? original = null, OverlayAnchor? previousAnchor = null)
    {
        var request = BeginRequest();
        _overlayRequest = request;
        var overlay = _overlay!;
        var anchor = previousAnchor ?? OverlayAnchor.ForWindow(foreground, cursor);
        overlay.Reset();

        try
        {
            if (original is null)
            {
                var captured = await _selection.CaptureForTranslationAsync(
                    foreground, cursor, _hotkey!.WindowHandle, request.Token);
                request.Token.ThrowIfCancellationRequested();
                if (captured.Text is null)
                {
                    overlay.ShowStatus(anchor, "取词未完成", captured.Problem!);
                    return;
                }
                original = captured.Text;
                anchor = anchor with { Selection = captured.Bounds };
            }

            overlay.SetSource(original);
            overlay.ShowStatus(anchor, "正在翻译", "正在等待DeepSeek返回译文。");
            string translated = await TranslateAsync(original, request.Token);
            request.Token.ThrowIfCancellationRequested();
            overlay.ShowTranslation(anchor, translated);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            // A newer request or a deliberate close already controls the interface.
        }
        catch (TranslationException error) when (!request.IsCancellationRequested)
        {
            switch (error.Recovery)
            {
                case Recovery.Retry:
                    overlay.ShowStatus(anchor, "翻译未完成", error.Message, "重试",
                        () => _ = TranslateInOverlayAsync(foreground, cursor, original, anchor));
                    break;
                case Recovery.Settings:
                    overlay.ShowStatus(anchor, "翻译未完成", error.Message, "打开设置", OpenSettings);
                    break;
                default:
                    overlay.ShowStatus(anchor, "翻译未完成", error.Message);
                    break;
            }
        }
        catch (TranslationException) when (request.IsCancellationRequested)
        {
            // The service failure arrived after the request was canceled.
        }
        finally
        {
            if (ReferenceEquals(_overlayRequest, request))
                _overlayRequest = null;

            FinishRequest(request);
        }
    }

    internal CancellationTokenSource BeginRequest()
    {
        _activeRequest?.Cancel();
        return _activeRequest = new CancellationTokenSource();
    }

    internal void FinishRequest(CancellationTokenSource request)
    {
        if (ReferenceEquals(_activeRequest, request))
            _activeRequest = null;
        request.Dispose();
    }

    internal Task<string> TranslateAsync(string original, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var prepared = TranslationText.Prepare(original);
        if (!TryReadKey(out string? key, out string? problem))
            throw new TranslationException(problem!, Recovery.Settings);

        return new DeepSeekClient(_httpClient).TranslateAsync(prepared, key!, cancellationToken);
    }

    private static bool TryReadKey(out string? key, out string? problem)
    {
        try
        {
            key = CredentialStore.Read();
            problem = key is not null && CredentialStore.IsValidKey(key) ? null : "请先配置DeepSeek API Key。";
        }
        catch (Win32Exception)
        {
            key = null;
            problem = "Windows凭据管理器暂时无法读取密钥。";
        }
        return problem is null;
    }

    private void DismissOverlay()
    {
        _overlayRequest?.Cancel();
        _overlay?.Reset();
    }

    private async Task ExitTrayAsync()
    {
        if (_exiting)
            return;

        _exiting = true;
        _activeRequest?.Cancel();
        await _selection.WaitForCompletionAsync();
        Shutdown();
    }

    internal void OpenPaste()
    {
        DismissOverlay();
        if (_paste is null)
        {
            _paste = new PasteWindow(this);
            _paste.Closed += (_, _) => _paste = null;
            _paste.Show();
        }
        else
        {
            _paste.WindowState = WindowState.Normal;
            _paste.Activate();
        }
    }

    internal void OpenSettings()
    {
        DismissOverlay();
        if (_settings is not null)
        {
            _settings.Activate();
            return;
        }

        bool hasKey = TryReadKey(out _, out string? problem);
        _settings = new SettingsWindow(hasKey, problem);
        if (_paste is { IsVisible: true })
        {
            _settings.Owner = _paste;
            _settings.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        _settings.Closed += (_, _) => _settings = null;
        _settings.Show();
    }

    internal static bool CopyTranslation(string text)
    {
        try
        {
            Clipboard.SetText(text);
            return true;
        }
        catch (ExternalException)
        {
            return false;
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _activeRequest?.Cancel();
        _hotkey?.Dispose();
        _ocrHotkey?.Dispose();
        if (_tray is not null)
        {
            _tray.Visible = false;
            _tray.ContextMenuStrip?.Dispose();
            _tray.Dispose();
        }
        _trayIcon?.Dispose();
        _httpClient.Dispose();
        if (_ownsInstance)
            _instance!.ReleaseMutex();
        _instance?.Dispose();

        base.OnExit(e);
    }
}
