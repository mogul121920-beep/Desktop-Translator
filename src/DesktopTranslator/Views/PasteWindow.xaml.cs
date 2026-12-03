using System;
using System.Threading;
using System.Threading.Tasks;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;

namespace DesktopTranslator;

public partial class PasteWindow : Window
{
    private readonly App _app;
    private CancellationTokenSource? _request;
    private bool _recognizing;
    private string? _ocrSource;
    private bool _closed;

    internal PasteWindow(App app)
    {
        _app = app;
        InitializeComponent();
        Loaded += (_, _) => SourceText.Focus();
        Closed += (_, _) => { _closed = true; _request?.Cancel(); };
    }

    private void OnSourceChanged(object sender, TextChangedEventArgs e)
    {
        var input = (TextBox)sender;
        if (_ocrSource is not null && input.Text != _ocrSource)
            _ocrSource = null;
        Count.Text = $"{input.Text.Length} / {TranslationText.MaxLength}";
        Count.Foreground = (System.Windows.Media.Brush)FindResource(
            input.Text.Length > TranslationText.MaxLength ? "ErrorInk" : "MutedInk");
    }

    private async void OnRecognizeScreenshot(object sender, RoutedEventArgs e) =>
        await RecognizeClipboardAsync();

    internal Task RecognizeClipboardAsync() => RecognizeImageAsync(Clipboard.GetImage);

    internal bool NotifyIfScreenshotBusy()
    {
        if (!_recognizing && _request is null)
            return false;
        SetStatus(_recognizing ? "正在识别上一张截图，请稍后再试。" : "正在翻译，请稍后再截图，或先取消翻译。");
        return true;
    }

    internal async Task RecognizeImageAsync(Func<System.Windows.Media.Imaging.BitmapSource?> readImage)
    {
        if (_closed || NotifyIfScreenshotBusy())
            return;

        _recognizing = true;
        OcrButton.IsEnabled = false;
        TranslateButton.IsEnabled = false;
        SourceText.IsReadOnly = true;
        SetStatus("正在本机识别截图…");

        try
        {
            var image = readImage();
            if (image is null)
                throw new TranslationException($"剪贴板没有图片。请先复制截图，或按 {GlobalHotkey.ScreenshotShortcut} 直接框选英文。");
            byte[] imageBytes = ScreenshotOcr.Encode(image);
            var recognized = await Task.Run(() => ScreenshotOcr.ReadWithQuality(imageBytes));
            if (_closed)
                return;

            SourceText.Text = recognized.Text;
            _ocrSource = recognized.Text;
            OutputText.Clear();
            CopyButton.IsEnabled = false;
            SettingsButton.Visibility = Visibility.Collapsed;
            SourceText.Focus();
            if (recognized.NeedsReview)
                SetStatus($"截图可能混入图线或符号。请缩小 {GlobalHotkey.ScreenshotShortcut} 框选范围，或先修正原文再翻译。", isError: true);
            else
                SetStatus("识别完成，请核对原文后再点「翻译」。");
        }
        catch (TranslationException error)
        {
            if (!_closed)
                SetOcrFailure(error.Message);
        }
        catch (ExternalException)
        {
            if (!_closed)
                SetOcrFailure("暂时无法读取剪贴板图片，请重试。");
        }
        catch (Exception error) when (error is Tesseract.TesseractException or DllNotFoundException
            or BadImageFormatException or TypeInitializationException or InvalidOperationException
            or NotSupportedException or System.IO.IOException)
        {
            if (!_closed)
                SetOcrFailure("本机截图识别未能启动。请检查 OCR 模型文件及 Visual C++ x64 运行库。");
        }
        finally
        {
            _recognizing = false;
            if (!_closed)
            {
                OcrButton.IsEnabled = true;
                TranslateButton.IsEnabled = true;
                SourceText.IsReadOnly = false;
            }
        }
    }

    private void SetOcrFailure(string message)
    {
        if (_ocrSource is not null && SourceText.Text == _ocrSource)
        {
            _ocrSource = null;
            SourceText.Clear();
            OutputText.Clear();
            CopyButton.IsEnabled = false;
        }
        SetStatus(message, isError: true);
    }

    private async void OnTranslate(object sender, RoutedEventArgs e)
    {
        if (_recognizing)
            return;
        if (_request is not null)
        {
            _request.Cancel();
            return;
        }

        var request = _app.BeginRequest();
        _request = request;
        string original = SourceText.Text;
        SourceText.IsReadOnly = true;
        OutputText.Clear();
        CopyButton.IsEnabled = false;
        SettingsButton.Visibility = Visibility.Collapsed;
        TranslateButton.Content = "取消";
        OcrButton.IsEnabled = false;
        SetStatus("正在翻译…");

        try
        {
            string translation = await _app.TranslateAsync(original, request.Token);
            request.Token.ThrowIfCancellationRequested();
            OutputText.Text = translation;
            CopyButton.IsEnabled = true;
            SetStatus("翻译完成。");
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            SetStatus("翻译已取消。");
        }
        catch (TranslationException error)
        {
            if (request.IsCancellationRequested)
            {
                SetStatus("翻译已取消。");
            }
            else
            {
                SetStatus(error.Message, isError: true);
                SettingsButton.Visibility = error.Recovery == Recovery.Settings ? Visibility.Visible : Visibility.Collapsed;
            }
        }
        finally
        {
            _request = null;
            _app.FinishRequest(request);
            SourceText.IsReadOnly = false;
            TranslateButton.Content = "翻译";
            OcrButton.IsEnabled = true;
        }
    }

    private void SetStatus(string message, bool isError = false)
    {
        Status.Text = message;
        Status.Foreground = (System.Windows.Media.Brush)FindResource(isError ? "ErrorInk" : "MutedInk");
        UIElementAutomationPeer.FromElement(Status)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private void OnSettings(object sender, RoutedEventArgs e) => _app.OpenSettings();

    private void OnCopy(object sender, RoutedEventArgs e)
    {
        bool copied = App.CopyTranslation(OutputText.Text);
        SetStatus(copied ? "已复制译文。" : "剪贴板正忙，请重试。", !copied);
    }
}
