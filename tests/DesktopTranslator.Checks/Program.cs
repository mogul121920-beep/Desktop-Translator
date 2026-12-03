using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DesktopTranslator;
using ScreenPoint = System.Drawing.Point;
using ScreenRectangle = System.Drawing.Rectangle;
using ScreenSize = System.Drawing.Size;

internal static class Program
{
    private const string Source = "The beacon pulses at 40Hz.";
    private const string Masked = "The beacon pulses at [[P1]].";
    private const string Target = "信标以40Hz的频率闪烁。";
    private const string PdfFixtureWord = "calibration";
    private const string PdfFixtureTitle = "Synthetic Selection Fixture";

    [STAThread]
    private static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        try
        {
            if (args is ["--live"])
                LiveCheck(Source, result => result.Contains("40Hz", StringComparison.Ordinal)).GetAwaiter().GetResult();
            else if (args is ["--live-formula"])
                LiveCheck("Divide by √rₘ and use z_j^3 as the baseline.", result =>
                    result.Contains("√rₘ", StringComparison.Ordinal) && result.Contains("z_j^3", StringComparison.Ordinal))
                    .GetAwaiter().GetResult();
            else if (args is ["--live-word"])
                LiveCheck(PdfFixtureWord, result => result.Contains("校准", StringComparison.Ordinal)
                    || result.Contains("标定", StringComparison.Ordinal)).GetAwaiter().GetResult();
            else if (args is ["--views", var folder])
                VerifyViews(folder);
            else if (args is ["--hotkey"])
                VerifyHotkey();
            else if (args is ["--ocr-picker"])
                VerifyScreenshotPicker();
            else if (args is ["--overlay-dismiss"])
                VerifyOverlayDismiss();
            else if (args is ["--overlay-paste"])
                VerifyOverlayPaste();
            else if (args is ["--ocr-state", var mode])
                VerifyManualOcrState(mode);
            else if (args is ["--write-ocr-fixture", var output])
                WritePublicOcrFixture(output);
            else if (args is ["--ocr-region", var imagePath, var sx, var sy, var sw, var sh]
                && int.TryParse(sx, out int x) && int.TryParse(sy, out int y)
                && int.TryParse(sw, out int w) && int.TryParse(sh, out int h))
                VerifyScreenshotRegion(imagePath, new Int32Rect(x, y, w, h));
            else if (args is ["--selection"])
                VerifySelection();
            else if (args is ["--clipboard"])
                ClipboardCheck.Run();
            else if (args is [var webMode, var webPid, var webExpected]
                && webMode is "--web-selection" or "--web-fallback" && uint.TryParse(webPid, out uint browserProcess))
                VerifyActiveReader(browserProcess, webExpected, "Synthetic Web Selection Fixture", webMode == "--web-fallback");
            else if (args is ["--reader-selection", var pid] && uint.TryParse(pid, out uint readerProcess))
                VerifyActiveReader(readerProcess, PdfFixtureWord);
            else if (args is ["--reader-selection", var pdfPid, var expected] && uint.TryParse(pdfPid, out uint pdfProcess))
                VerifyActiveReader(pdfProcess, expected);
            else
            {
                VerifyText();
                VerifyPlacement();
                Equal(new ScreenRectangle(-100, 10, 70, 40),
                    ScreenshotRegionPicker.GetRegion(new Point(-30, 50), new Point(-155, 10),
                        new ScreenRectangle(-100, 0, 100, 100)), "Clamp reverse screen drag on a negative monitor");
                VerifyScreenshotOcr();
                VerifyReaderProof();
                VerifyReaderCopyTiming().GetAwaiter().GetResult();
                VerifyApi().GetAwaiter().GetResult();
            }
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"Check failed: {error.Message}");
            return 1;
        }
    }

    private static void VerifyText()
    {
        var single = TranslationText.Prepare(Source);
        Equal(Masked, single.MaskedText, "Numeric unit shielding");
        Equal(Target, single.Restore("信标以[[P1]]的频率闪烁。"), "Numeric unit restoration");

        var pieces = TranslationText.Prepare(
            "See https://example.com/a?test=1, use \x60ReadSensor()\x60.\r\nEmail fixture@example.com about v2.4 and [[P1]].");
        Equal("See [[P2]], use [[P3]].\nEmail [[P4]] about [[P5]] and [[P6]].", pieces.MaskedText,
            "URL, code, email, version, and literal marker shielding");
        Equal("参见https://example.com/a?test=1，使用\x60ReadSensor()\x60。\n就v2.4和[[P1]]发邮件给fixture@example.com。",
            pieces.Restore("参见[[P2]]，使用[[P3]]。\n就[[P5]]和[[P6]]发邮件给[[P4]]。"), "Round trip");

        foreach (string text in new[] { "    ", "这是中文。", "123", "\x60var reading = 20;\x60",
            "const reading = 20;", "HTTPS://example.org", new string('x', 1501) })
        {
            ExpectFailure(() => TranslationText.Prepare(text), Recovery.None);
        }

        foreach (string output in new[] { "", "已记录数据。", "[[P1]] [[P1]]", "[[P2]]", "[[P1]]\n\n新段落" })
            ExpectFailure(() => single.Restore(output), Recovery.Retry);

        ExpectFailure(() => single.Restore("[[P1]]"), Recovery.Retry);
        ExpectFailure(() => single.Restore(Masked), Recovery.Retry);
        ExpectFailure(() => single.Restore("\x60\x60\x60zh\n有效中文[[P1]]。\n\x60\x60\x60"), Recovery.Retry);
        Equal("SoftMax", TranslationText.Prepare("SoftMax").Restore("SoftMax"), "Do not reject unchanged technical labels");
        var singleWord = TranslationText.Prepare(PdfFixtureWord);
        Equal("校准", singleWord.Restore("校准"), "Plain single-word translation");
        ExpectFailure(() => singleWord.Restore("81.测量"), Recovery.Retry);

        var limit = TranslationText.Prepare(new string('a', 1500));
        Equal(1500, limit.MaskedText.Length, "Exact length boundary");

        var blocks = TranslationText.Prepare("Read this.\n\nThe voltage is +5.00V.");
        Equal("请阅读。\n\n电压为+5.00V。", blocks.Restore("请阅读。\n\n电压为[[P1]]。"), "Paragraphs and signed numbers");
        ExpectFailure(() => blocks.Restore("请阅读。电压为[[P1]]。"), Recovery.Retry);
        const string wrapped = "The panel displays a short message when a\r\n"
            + "simulated frame arrives at the input buffer.";
        const string merged = "The panel displays a short message when a "
            + "simulated frame arrives at the input buffer.";
        var copied = SelectionCapture.ConfirmReaderSelection(
            new SelectionResult(null, null, MayTryCopy: true), new SelectionResult(wrapped, null));
        Equal(merged, copied.Text, "Join the synthetic PDF selection before showing it");
        var paragraph = TranslationText.Prepare(wrapped);
        Equal(merged, paragraph.MaskedText, "Join the same visual wrap in manual input");
        const string translated = "当模拟帧到达输入缓冲区时，面板会显示一条简短消息。";
        Equal(translated, paragraph.Restore(translated), "Accept a single-line translation of a wrapped sentence");
        Equal("We are learning.\n\nThis paragraph stays.", ReaderSelectionText.JoinWrappedProse(
            "We are learn-\r\n ing.\r\n\r\nThis paragraph stays."), "Reconnect clear hyphenation without collapsing paragraphs");
        Equal("A few-shot baseline.", ReaderSelectionText.JoinWrappedProse("A few-\nshot baseline."), "Keep a real technical hyphen");
        Equal("Compare the methods:\n1. Baseline\n2. Test", ReaderSelectionText.JoinWrappedProse(
            "Compare the methods:\n1. Baseline\n2. Test"), "Keep list structure");
        Equal("Results.\nNext step.", ReaderSelectionText.JoinWrappedProse("Results.\nNext step."), "Preserve explicit boundaries");
        Equal("We learned rich representations.", ReaderSelectionText.JoinWrappedProse(
            "We learned rich repre-\nsentations."), "Reconnect a known academic word");
        Equal("Use convolutional features and a few-shot baseline.", ReaderSelectionText.JoinWrappedProse(
            "Use convolu-\ntional features and a few-\nshot baseline."), "Preserve genuine hyphens");
        ExpectFailure(() => TranslationText.Prepare("The beacon \uFFFD flashes."), Recovery.None);
        var formula = TranslationText.Prepare("Divide by √rₘ and use z_j^3 or $ab^T$.");
        Equal("Divide by [[P1]] and use [[P2]] or [[P3]].", formula.MaskedText, "Keep each equation intact");
        Equal("除以√rₘ，然后用z_j^3或$ab^T$。", formula.Restore("除以[[P1]]，然后用[[P2]]或[[P3]]。"), "Restore formulas literally");
        Console.WriteLine("Passed: local input validation, paragraph checks, literal markers and protected spans.");
    }

    private static async Task VerifyApi()
    {
        var translation = TranslationText.Prepare(Source);
        using var inspect = new HttpClient(new Stub(async (request, token) =>
        {
            Equal(HttpMethod.Post, request.Method, "HTTP method");
            Equal("https://api.deepseek.com/chat/completions", request.RequestUri!.AbsoluteUri, "DeepSeek endpoint");
            Equal("Bearer", request.Headers.Authorization?.Scheme, "Authentication scheme");
            Equal("synthetic-demo-token", request.Headers.Authorization?.Parameter, "Test authorization header");

            using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            var body = json.RootElement;
            Equal("deepseek-flash", body.GetProperty("model").GetString(), "Model");
            Equal("disabled", body.GetProperty("thinking").GetProperty("type").GetString(), "Thinking disabled");
            Equal(false, body.GetProperty("stream").GetBoolean(), "Non-streaming");
            Equal(1536, body.GetProperty("max_tokens").GetInt32(), "Token limit");
            Equal("system", body.GetProperty("messages")[0].GetProperty("role").GetString(), "System prompt role");
            Equal(Masked, body.GetProperty("messages")[1].GetProperty("content").GetString(), "Protected user text");

            return Reply(200, """{"choices":[{"finish_reason":"stop","message":{"content":"信标以[[P1]]的频率闪烁。"}}]}""");
        }));
        Equal(Target, await new DeepSeekClient(inspect).TranslateAsync(translation, "synthetic-demo-token", default), "API response");

        foreach (var (status, body, recovery) in new (int, string, Recovery)[]
        {
            (401, "{}", Recovery.Settings),
            (402, "{}", Recovery.Retry),
            (429, "{}", Recovery.Retry),
            (503, "{}", Recovery.Retry),
            (422, "{}", Recovery.None),
            (200, """{"choices":[{"finish_reason":"length"}]}""", Recovery.None),
            (200, """{"choices":[{"finish_reason":"content_filter"}]}""", Recovery.None),
            (200, """{"choices":[{"finish_reason":"stop","message":{"content":"信标闪烁。"}}]}""", Recovery.Retry),
            (200, """{"choices":[]}""", Recovery.Retry),
            (200, "not json", Recovery.Retry),
        })
        {
            using var fake = new HttpClient(new Stub((_, _) => Task.FromResult(Reply(status, body))));
            try
            {
                await new DeepSeekClient(fake).TranslateAsync(translation, "synthetic-demo-token", default);
                throw new InvalidOperationException($"Expected an API failure for HTTP {status}.");
            }
            catch (TranslationException failure)
            {
                Equal(recovery, failure.Recovery, $"Recovery for HTTP {status}");
            }
        }

        using var pending = new HttpClient(new Stub(async (_, token) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return Reply(200, "{}");
        }));
        using var cancellation = new CancellationTokenSource();
        Task<string> requestTask = new DeepSeekClient(pending).TranslateAsync(translation, "synthetic-demo-token", cancellation.Token);
        cancellation.Cancel();
        try
        {
            await requestTask;
            throw new InvalidOperationException("The canceled API request completed.");
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            // Expected for a superseded request.
        }

        Console.WriteLine("Passed: DeepSeek request, authentication, failure mapping, truncated output and cancellation.");
    }

    private static async Task LiveCheck(string source, Func<string, bool> matches)
    {
        string? key = Environment.GetEnvironmentVariable("DEEPSEEK_API_KEY");
        if (key is null || !CredentialStore.IsValidKey(key))
            throw new InvalidOperationException("DEEPSEEK_API_KEY is unavailable for the live check.");

        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
        var client = new DeepSeekClient(http);
        var timer = Stopwatch.StartNew();
        string result = await client.TranslateAsync(TranslationText.Prepare(source), key, default);
        if (!matches(result))
            throw new InvalidOperationException("DeepSeek did not return the expected translation for the fixture.");

        Console.WriteLine($"Live DeepSeek check passed in {timer.Elapsed.TotalSeconds:F2}s.");
        Console.WriteLine(result);
    }

    private static void VerifyHotkey()
    {
        using var hotkey = new GlobalHotkey(() => { });
        Equal(true, hotkey.Registered, $"RegisterHotKey for Alt+T (Windows error {hotkey.RegistrationError})");
        Console.WriteLine("Passed: Windows registered Alt+T on the tray message window.");
    }

    private static void VerifyPlacement()
    {
        var area = new ScreenRectangle(0, 0, 1920, 1040);
        var card = new ScreenSize(416, 162);
        var selection = new ScreenRectangle(135, 129, 226, 44);
        var anchor = new OverlayAnchor(new ScreenPoint(1040, 700), selection);
        Equal(new ScreenPoint(135, 187), anchor.Place(area, card), "Use selection, not the mouse location");

        selection = new ScreenRectangle(1650, 960, 220, 32);
        anchor = new OverlayAnchor(new ScreenPoint(1870, 981), selection);
        Equal(new ScreenPoint(1504, 784), anchor.Place(area, card), "Flip above the selection and clamp at the screen edge");

        area = new ScreenRectangle(-1920, -180, 1920, 1040);
        selection = new ScreenRectangle(-1700, -100, 102, 24);
        anchor = new OverlayAnchor(new ScreenPoint(40, 20), selection);
        Equal(new ScreenPoint(-1649, -88), anchor.ScreenPoint, "Choose the selection monitor over the mouse monitor");
        Equal(new ScreenPoint(-1700, -62), anchor.Place(area, card), "Keep physical negative monitor coordinates");

        anchor = new OverlayAnchor(new ScreenPoint(-1900, 840));
        Equal(new ScreenPoint(-1900, 664), anchor.Place(area, card), "Pointer fallback stays inside the same monitor");
        Console.WriteLine("Passed: selection placement, screen edges, and negative multi-monitor coordinates.");
    }

    private static void VerifyReaderProof()
    {
        var adjacentBounds = new ScreenRectangle(62, 101, 109, 30);
        var stale = new SelectionResult("81.nearby caption", null, adjacentBounds, MayTryCopy: true);
        var word = new SelectionResult(PdfFixtureWord, null);
        var confirmed = SelectionCapture.ConfirmReaderSelection(stale, word);
        Equal(PdfFixtureWord, confirmed.Text, "The reader's copied word replaces the adjacent UI Automation line");
        Equal(null, confirmed.Bounds, "Discard bounds for the adjacent line");
        Equal(PdfFixtureWord, TranslationText.Prepare(confirmed.Text!).MaskedText, "Send the exact confirmed word to DeepSeek");

        var failed = SelectionCapture.ConfirmReaderSelection(stale, new SelectionResult(null, "剪贴板正忙。"));
        Equal(null, failed.Text, "A failed reader copy cannot send the stale UI Automation text");
        Equal("剪贴板正忙。", failed.Problem, "Report the reader copy failure");

        var matched = SelectionCapture.ConfirmReaderSelection(stale with { Text = "calibration\r\n" }, word);
        Equal(adjacentBounds, matched.Bounds, "Reuse bounds only for the same selection");

        var blocked = SelectionCapture.ConfirmReaderSelection(
            new SelectionResult(null, "安全输入框中的内容无法取词。", Restricted: true), word);
        Equal(null, blocked.Text, "Do not accept copied content after a password-field refusal");
        var dense = SelectionCapture.ConfirmReaderSelection(stale,
            new SelectionResult("calibration", null));
        Equal("calibration", dense.Text, "Only the highlighted dense-PDF word is sent");
        Equal(null, dense.Bounds, "Wrong-line geometry is discarded");
        Equal("efficient flowing", ReaderSelectionText.Normalize("e\uFB03cient \uFB02owing"), "PDF ligatures");
        Equal("learning", ReaderSelectionText.Normalize("learn\u00AD\r\n ing"), "Explicit discretionary wrap");
        Equal("few-\nshot", ReaderSelectionText.Normalize("few-\r\nshot"), "Visible hard hyphen stays intact");
        Equal("method.\nNext", ReaderSelectionText.Normalize("method.\r\nNext"), "Ordinary line boundaries stay intact");
        Console.WriteLine("Passed: authoritative reader text, adjacent-line rejection, and confirmed PDF geometry.");
    }

    private static async Task VerifyReaderCopyTiming()
    {
        var pendingGeometry = new TaskCompletionSource<SelectionResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var capture = SelectionCapture.CaptureReaderAsync(pendingGeometry.Task, Task.FromResult(true), () =>
        {
            started.SetResult(true);
            return Task.FromResult<SelectionResult?>(new("calibration", null));
        }, default);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(2));
        pendingGeometry.SetResult(new(null, "Timed-out text provider"));
        var result = await capture;
        Equal("calibration", result.Text, "The selected PDF word survives a text-provider timeout");
        Equal(null, result.Bounds, "Timed-out geometry is not used");

        var refused = await SelectionCapture.CaptureReaderAsync(
            Task.FromResult(new SelectionResult(null, "Protected focus", Restricted: true)), Task.FromResult(false),
            () => throw new InvalidOperationException("Protected focus must never issue Ctrl+C"), default);
        Equal(null, refused.Text, "Protected focus stays blocked");

        var noProof = await SelectionCapture.CaptureReaderAsync(
            Task.FromResult(new SelectionResult("stale line", null, MayTryCopy: true)),
            new TaskCompletionSource<bool>().Task, () => throw new InvalidOperationException("No focus proof"),
            default);
        Equal(null, noProof.Text, "A plausible range cannot substitute for focus proof");
        var switched = await SelectionCapture.CaptureReaderAsync(
            Task.FromResult(new SelectionResult(null, SelectionCapture.WindowChanged)), Task.FromResult(true),
            () => Task.FromResult<SelectionResult?>(new("previous selection", null)), default);
        Equal(null, switched.Text, "A final foreground change stops previously copied content from being sent");
        Equal(SelectionCapture.WindowChanged, switched.Problem, "Explain that the foreground changed");
        var web = await SelectionCapture.CaptureReaderAsync(
            Task.FromResult(new SelectionResult("Open test handbook", null, new ScreenRectangle(10, 4, 90, 24),
                VerifiedWebSelection: true)), Task.FromResult(false),
            () => throw new InvalidOperationException("Fallback must not call Ctrl+C"), default);
        Equal("Open test handbook", web.Text, "Verified HTML selection can be read without clipboard permission");
        Equal(true, SelectionCapture.IsHtmlDocumentAddress("https://example.com/handbook"), "Accept HTML webpage");
        Equal(true, SelectionCapture.IsHtmlDocumentAddress("file:///C:/test/sample.html"), "Accept local HTML");
        foreach (var address in new[] { "https://example.com/show.PDF?download=1", "file:///C:/test/sample%2ePDF",
                 "chrome-extension://abc/index.html", "edge://settings/profiles", "file:///C:/test/sample.txt", "" })
            Equal(false, SelectionCapture.IsHtmlDocumentAddress(address), "Do not use the HTML fallback for " + address);
        Console.WriteLine("Passed: reader copy continues without range geometry, not without a verified focus.");
    }

    private static void VerifyActiveReader(uint expectedProcess, string expected, string fixtureTitle = PdfFixtureTitle, bool webFallback = false)
    {
        nint fixture = 0;
        EnumWindows((window, _) =>
        {
            NativeMethods.GetWindowThreadProcessId(window, out uint windowProcess);
            if (windowProcess != expectedProcess)
                return true;

            var title = new StringBuilder(160);
            GetWindowText(window, title, title.Capacity);
            if (!title.ToString().Contains(fixtureTitle, StringComparison.Ordinal))
                return true;

            fixture = window;
            return false;
        }, 0);
        if (fixture == 0)
            throw new InvalidOperationException("The separately launched browser fixture window was not found.");

        if (NativeMethods.GetForegroundWindow() != fixture)
        {
            SetForegroundWindow(fixture);
            Thread.Sleep(40);
        }

        nint foreground = NativeMethods.GetForegroundWindow();
        Equal(fixture, foreground, "The separately launched fixture browser must be foreground");
        if (!NativeMethods.GetWindowRect(foreground, out var rect))
            throw new InvalidOperationException("The PDF fixture window geometry is unavailable.");

        var point = new ScreenPoint(rect.Left + (rect.Right - rect.Left) / 2, rect.Top + (rect.Bottom - rect.Top) / 2);
        if (fixtureTitle != PdfFixtureTitle)
            GetCursorPos(out point);
        if (webFallback)
        {
            var web = SelectionCapture.TryReadBrowserSelection(foreground, point);
            if (expected == "BLOCK")
                Equal(null, web, "Do not read a protected, unfocused, or unselected webpage field");
            else
            {
                Equal(expected, web?.Text, "Read the actual HTML selection from the focused document");
                Equal(true, web?.VerifiedWebSelection, "Verify browser selection without simulating Ctrl+C");
            }
            Console.WriteLine("Passed: focused HTML-only fallback");
            return;
        }
        using var owner = new HwndSource(new HwndSourceParameters("Verified PDF clipboard check")
        {
            ParentWindow = new nint(-3), WindowStyle = 0
        });
        var capture = new SelectionCapture();
        var selection = WaitWithDispatcher(capture.CaptureForTranslationAsync(foreground, point, owner.Handle, default));
        if (expected == "BLOCK")
        {
            Equal(null, selection.Text, "Do not return password or unselected content");
            Console.WriteLine("Passed: production capture returned no protected text");
            return;
        }
        if (selection.Text is null)
            throw new InvalidOperationException(selection.Problem);

        Equal(expected, selection.Text, $"Production capture: expected [{expected}], got [{selection.Text}]");
        Console.WriteLine($"Passed: foreground PDF, production Ctrl+C transaction and exact selected text: {expected}.");
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(nint window, StringBuilder title, int capacity);

    private delegate bool EnumWindow(nint window, nint parameter);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindow callback, nint parameter);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint window);

    private static void VerifyOverlayPaste()
    {
        var app = new App();
        app.InitializeComponent();
        var overlay = new OverlayWindow(() => { }, app.OpenPaste);
        var anchor = new OverlayAnchor(new ScreenPoint(100, 100));
        try
        {
            overlay.ShowTranslation(anchor, "测试译文");
            var paste = (Button)overlay.FindName("ManualPasteButton");
            var copy = (Button)overlay.FindName("ActionButton");
            Equal(true, paste.IsVisible, "Manual paste is visible after translation");
            Equal(true, copy.IsVisible, "Copy translation remains available");

            overlay.ShowStatus(anchor, "取词未完成", "测试错误");
            Equal(true, paste.IsVisible, "Manual paste is visible after capture failure");
            Equal(false, copy.IsVisible, "Capture failure does not display a duplicate button");
            overlay.ShowTranslation(anchor, "测试译文");

            paste.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            PasteWindow? opened = null;
            foreach (Window window in app.Windows)
                if (window is PasteWindow candidate && candidate.IsVisible)
                    opened = candidate;
            if (opened is null)
                throw new InvalidOperationException("The overlay action did not open the manual paste window.");
            Equal(true, opened.FindName("SourceText") is TextBox, "Existing manual input is available");
            opened.Close();
            Console.WriteLine("Passed: manual paste is always available, keeps Copy translation, and opens the existing editor.");
        }
        finally
        {
            overlay.Close();
        }
    }

    private static void VerifyOverlayDismiss()
    {
        var app = new App();
        app.InitializeComponent();
        int outsideClicks = 0, dismissals = 0;
        var outside = new Button
        {
            Content = "Outside-click test fixture",
            Width = 160, Height = 50,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(22)
        };
        outside.Click += (_, _) => outsideClicks++;
        var fixture = new Window
        {
            Title = "Desktop Translator click-away check",
            Left = 80, Top = 80, Width = 690, Height = 310,
            Topmost = true, ShowInTaskbar = false, Content = outside
        };

        OverlayWindow? overlay = null;
        overlay = new OverlayWindow(() => { dismissals++; overlay!.Reset(); }, () => { });
        GetCursorPos(out var cursor);
        try
        {
            fixture.Show();
            fixture.Activate();
            PumpInput();
            var point = fixture.PointToScreen(new Point(265, 55));
            var anchor = new OverlayAnchor(new ScreenPoint((int)point.X, (int)point.Y));
            overlay.ShowTranslation(anchor, "测试译文");
            Equal(true, overlay.IsVisible, $"Fixture overlay stays visible before input ({dismissals} dismissals)");
            var result = (TextBox)overlay.FindName("Result");
            var inner = result.PointToScreen(new Point(18, 8));
            var outer = outside.PointToScreen(new Point(15, 15));
            ClickFixture(new WindowInteropHelper(overlay).Handle, inner);
            Equal(true, overlay.IsVisible, "Clicking the translation does not close it");
            Equal(0, dismissals, "No inside dismissal");

            ClickFixture(new WindowInteropHelper(fixture).Handle, outer);
            Equal(false, overlay.IsVisible, "Clicking outside dismisses the translation");
            Equal(1, dismissals, "One outside dismissal");
            Equal(1, outsideClicks, "The same outside click reaches the original window");

            overlay.ShowStatus(anchor, "正在翻译", "测试等候状态");
            PumpInput();
            ClickFixture(new WindowInteropHelper(fixture).Handle, outer);
            Equal(false, overlay.IsVisible, "Clicking outside dismisses the pending state too");
            Equal(2, dismissals, "The reopened popup still dismisses");
            Equal(2, outsideClicks, "The second outside click also passes through");
            Console.WriteLine("Passed: real Windows mouse clicks inside and outside, underlying button activation, and popup reopen.");
        }
        finally
        {
            overlay.Close();
            fixture.Close();
            SetCursorPos(cursor.X, cursor.Y);
        }
    }

    private static void ClickFixture(nint window, Point screen)
    {
        var point = new ScreenPoint((int)screen.X, (int)screen.Y);
        Equal(true, NativeMethods.IsInsideWindow(window, point), "Send test input only to the fixture window");
        Equal(true, SetCursorPos(point.X, point.Y), "Move to fixture point");
        PumpInput();
        Equal(true, NativeMethods.IsInsideWindow(window, point), "Fixture is still unobstructed");
        MouseEvent(0x0002, 0, 0, 0, 0);
        MouseEvent(0x0004, 0, 0, 0, 0);
        PumpInput();
    }

    private static void PumpInput() =>
        WaitWithDispatcher(Task.Run(async () => { await Task.Delay(180); return true; }));

    [DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out ScreenPoint point);

    [DllImport("user32.dll", EntryPoint = "mouse_event")]
    private static extern void MouseEvent(uint flags, uint dx, uint dy, uint data, nuint extra);

    private static void VerifyScreenshotPicker()
    {
        using var hotkey = new GlobalHotkey(() => { }, NativeMethods.VirtualKeyQ);
        Equal(true, hotkey.Registered, $"Register Alt+Q (Win32 {hotkey.RegistrationError})");

        var app = new App();
        app.InitializeComponent();
        var label = new TextBlock
        {
            Text = "Signal Mixer", FontSize = 25,
            FontFamily = new FontFamily("Times New Roman"), Foreground = Brushes.Black,
            Padding = new Thickness(25, 16, 0, 0), Background = Brushes.PeachPuff
        };
        var fixture = new Window
        {
            Title = "Screenshot picker fixture", Left = 120, Top = 120, Width = 390, Height = 145,
            Topmost = true, Content = label, ShowInTaskbar = false
        };
        GetCursorPos(out var cursor);
        try
        {
            fixture.Show();
            fixture.Activate();
            PumpInput();
            Point start = label.PointToScreen(new Point(8, 3));
            Point end = label.PointToScreen(new Point(305, 66));
            var monitor = System.Windows.Forms.Screen.FromPoint(
                new ScreenPoint((int)start.X, (int)start.Y)).Bounds;
            var picker = new ScreenshotRegionPicker(monitor);
            Exception? inputError = null;
            picker.Loaded += async (_, _) =>
            {
                try
                {
                    await Task.Delay(180);
                    nint handle = new WindowInteropHelper(picker).Handle;
                    var first = new ScreenPoint((int)start.X, (int)start.Y);
                    var last = new ScreenPoint((int)end.X, (int)end.Y);
                    Equal(true, NativeMethods.IsInsideWindow(handle, first), "Picker covers first point");
                    Equal(true, NativeMethods.IsInsideWindow(handle, last), "Picker covers second point");
                    SetCursorPos(first.X, first.Y);
                    await Task.Delay(80);
                    MouseEvent(0x0002, 0, 0, 0, 0);
                    try
                    {
                        SetCursorPos(last.X, last.Y);
                        await Task.Delay(90);
                    }
                    finally { MouseEvent(0x0004, 0, 0, 0, 0); }
                    await Task.Delay(220);
                    if (picker.IsVisible)
                        throw new InvalidOperationException("The finished drag did not close the picker.");
                }
                catch (Exception error)
                {
                    inputError = error;
                    if (picker.IsVisible)
                        picker.Close();
                }
            };
            picker.ShowDialog();
            if (inputError is not null)
                throw inputError;
            var region = picker.Region ?? throw new InvalidOperationException("Drag did not select a region.");
            PumpInput();
            string selected = ScreenshotOcr.Read(ScreenshotOcr.Encode(ScreenshotRegionPicker.Capture(region)));
            Equal("Signal Mixer", selected, $"OCR sees only the selected fixture, got [{selected}]");
            Console.WriteLine("Passed: Alt+Q registration, real mouse drag, screen capture behind picker, and local OCR.");
        }
        finally
        {
            fixture.Close();
            SetCursorPos(cursor.X, cursor.Y);
        }
    }

    private static void VerifyManualOcrState(string mode)
    {
        const string label = "Signal Mixer";
        var drawing = new DrawingVisual();
        using (var context = drawing.RenderOpen())
        {
            context.DrawRectangle(Brushes.PeachPuff, null, new Rect(0, 0, 330, 50));
            var text = new FormattedText(label, System.Globalization.CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight, new Typeface("Times New Roman"), 26, Brushes.Black, 1);
            context.DrawText(text, new Point(15, 8));
        }
        var image = new RenderTargetBitmap(330, 50, 96, 96, PixelFormats.Pbgra32);
        image.Render(drawing);
        var app = new App();
        app.InitializeComponent();
        var paste = new PasteWindow(app);
        var input = (TextBox)paste.FindName("SourceText");
        var status = (TextBlock)paste.FindName("Status");
        try
        {
            WaitWithDispatcher(Dispatcher.CurrentDispatcher.InvokeAsync(Check).Task.Unwrap());
        }
        finally { paste.Close(); }

        async Task<bool> Check()
        {
            var pending = paste.RecognizeImageAsync(() => image);
            if (mode == "busy")
            {
                await paste.RecognizeImageAsync(() => throw new InvalidOperationException("Busy OCR must not read another image"));
                Equal(true, status.Text.Contains("稍后"), "Show feedback when a screenshot arrives during OCR");
            }
            await pending;
            Equal(label, input.Text, "First successful OCR fills the input");
            if (mode == "stale")
            {
                await paste.RecognizeImageAsync(() => null);
                Equal("", input.Text, "Failed new OCR clears the old unedited OCR result");
                await paste.RecognizeImageAsync(() => image);
                input.Text = "User-edited text.";
                await paste.RecognizeImageAsync(() => null);
                Equal("User-edited text.", input.Text, "Failed OCR does not change manual input");
            }
            Console.WriteLine("Passed: manual OCR state " + mode);
            return true;
        }
    }

    private static void VerifyScreenshotOcr()
    {
        const string label = "Signal Mixer";
        var drawing = new DrawingVisual();
        using (var context = drawing.RenderOpen())
        {
            context.DrawRectangle(Brushes.PeachPuff, null, new Rect(0, 0, 330, 50));
            var text = new FormattedText(label, System.Globalization.CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight, new Typeface("Times New Roman"), 26, Brushes.Black, 1);
            context.DrawText(text, new Point(15, 8));
        }
        var image = new RenderTargetBitmap(330, 50, 96, 96, PixelFormats.Pbgra32);
        image.Render(drawing);
        Equal(label, ScreenshotOcr.Read(ScreenshotOcr.Encode(image)), "Recognize the figure label locally");
        try
        {
            TranslationText.Prepare("\uFFFD\uFFFD\uFFFD");
            throw new InvalidOperationException("Garbled PDF text must not be sent for translation.");
        }
        catch (TranslationException failure)
        {
            Equal("PDF 选区返回乱码。请按 Alt+Q 框选英文，松开鼠标后自动识别。", failure.Message,
                "Garbled PDF popup gives the current screenshot shortcut and flow");
        }
        Console.WriteLine("Passed: local screenshot OCR reads Signal Mixer and garbled copy points to screenshot mode.");
    }

    private static void WritePublicOcrFixture(string path)
    {
        // Render invented text to pixels; do not capture or read the desktop.
        var drawing = new DrawingVisual();
        using (var context = drawing.RenderOpen())
        {
            context.DrawRectangle(Brushes.PeachPuff, null, new Rect(0, 0, 330, 50));
            var text = new FormattedText("Signal Mixer", System.Globalization.CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight, new Typeface("Times New Roman"), 26, Brushes.Black, 1);
            context.DrawText(text, new Point(15, 8));
        }
        var image = new RenderTargetBitmap(330, 50, 96, 96, PixelFormats.Pbgra32);
        image.Render(drawing);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var output = File.Create(path);
        encoder.Save(output);
    }

    private static void VerifyScreenshotRegion(string path, Int32Rect bounds)
    {
        using var stream = File.OpenRead(path);
        var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        var crop = new CroppedBitmap(decoder.Frames[0], bounds);
        var result = ScreenshotOcr.Read(ScreenshotOcr.Encode(crop));
        Equal("Signal Mixer", result, $"Read the rendered synthetic image region, recognized: {result}");
        Console.WriteLine("Passed: OCR read the label from the rendered fixture.");
    }

    private static void VerifySelection()
    {
        var application = new App();
        application.InitializeComponent();
        var text = new TextBox { Text = Source };
        var password = new PasswordBox { Password = "public-example-not-a-password" };
        var richText = new RichTextBox();
        var nested = new TextBox { Text = "This child has no selection" };
        var heading = new Run("Related Work");
        richText.Document.Blocks.Add(new Paragraph(heading));
        richText.Document.Blocks.Add(new Paragraph(new InlineUIContainer(nested)));
        AutomationProperties.SetAutomationId(text, "FixtureText");
        AutomationProperties.SetAutomationId(password, "FixturePassword");
        AutomationProperties.SetAutomationId(nested, "FixtureEmptyChild");
        var panel = new StackPanel();
        panel.Children.Add(text);
        panel.Children.Add(password);
        panel.Children.Add(richText);
        var fixture = new Window
        {
            Title = "Desktop Translator selection check",
            ShowInTaskbar = false,
            ShowActivated = false,
            Opacity = 0,
            Width = 260,
            Height = 250,
            Content = panel
        };

        try
        {
            fixture.Show();
            nint handle = new WindowInteropHelper(fixture).Handle;

            text.SelectAll();
            Equal(Source, ReadFixture(handle, "FixtureText").Text, "UI Automation reads the actual selection");

            text.Select(0, 0);
            Equal(null, ReadFixture(handle, "FixtureText").Text, "UI Automation ignores the insertion point");

            var protectedSelection = ReadFixture(handle, "FixturePassword");
            Equal(null, protectedSelection.Text, "UI Automation refuses the password field");
            Equal("安全输入框中的内容无法取词。", protectedSelection.Problem, "Password selection explanation");
            Equal(true, protectedSelection.Restricted, "Password fields stop alternate capture");

            richText.Selection.Select(heading.ContentStart, heading.ContentEnd);
            Equal("Related Work", ReadFixture(handle, "FixtureEmptyChild").Text,
                "An empty child text pattern does not hide the document selection");
            Console.WriteLine("Passed: UI Automation selection, empty child provider, and password field.");
        }
        finally
        {
            fixture.Close();
        }
    }

    private static SelectionResult ReadFixture(nint handle, string id)
    {
        var completion = new TaskCompletionSource<SelectionResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var worker = new Thread(() =>
        {
            try
            {
                var element = AutomationElement.FromHandle(handle).FindFirst(
                    TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, id));
                if (element is null)
                    throw new InvalidOperationException($"UI Automation fixture unavailable: {id}");

                completion.SetResult(SelectionCapture.ReadElement(element));
            }
            catch (Exception error)
            {
                completion.SetException(error);
            }
        }) { IsBackground = true };
        worker.SetApartmentState(ApartmentState.MTA);
        worker.Start();

        return WaitWithDispatcher(completion.Task.WaitAsync(TimeSpan.FromSeconds(4)));
    }

    private static T WaitWithDispatcher<T>(Task<T> result)
    {
        var dispatcher = Dispatcher.CurrentDispatcher;
        var frame = new DispatcherFrame();
        _ = result.ContinueWith(_ => dispatcher.BeginInvoke(() => frame.Continue = false), TaskScheduler.Default);
        Dispatcher.PushFrame(frame);
        return result.GetAwaiter().GetResult();
    }

    private static void VerifyViews(string folder)
    {
        var app = new App();
        app.InitializeComponent();
        Directory.CreateDirectory(folder);

        var paste = new PasteWindow(app);
        ((TextBox)paste.FindName("SourceText")).Text = Source;
        ((TextBox)paste.FindName("OutputText")).Text = Target;
        ((Button)paste.FindName("CopyButton")).IsEnabled = true;
        Render(paste, 544, 508, Path.Combine(folder, "paste.png"));

        var settings = new SettingsWindow(true, null);
        Render(settings, 434, 0, Path.Combine(folder, "settings.png"));

        var overlay = new OverlayWindow(() => { }, app.OpenPaste);
        overlay.SetSource(PdfFixtureWord);
        var result = (TextBox)overlay.FindName("Result");
        result.Text = "校准";
        result.Visibility = Visibility.Visible;
        var action = (Button)overlay.FindName("ActionButton");
        action.Visibility = Visibility.Visible;
        action.Content = "复制译文";
        Render(overlay, 416, 0, Path.Combine(folder, "overlay.png"));

        Console.WriteLine("Passed: loaded and rendered the three WPF layouts.");
    }

    private static void Render(Window window, int width, int height, string path)
    {
        var control = (FrameworkElement)window.Content;
        if (height == 0)
        {
            control.Measure(new Size(width, double.PositiveInfinity));
            height = (int)Math.Ceiling(control.DesiredSize.Height);
        }
        var size = new Size(width, height);
        control.Measure(size);
        var area = new Rect(size);
        control.Arrange(area);
        control.UpdateLayout();

        var preview = new DrawingVisual();
        using (var context = preview.RenderOpen())
        {
            context.DrawRectangle(window.Background, null, area);
            context.DrawRectangle(new VisualBrush(control) { Stretch = Stretch.None }, null, area);
        }

        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(preview);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(path);
        encoder.Save(file);
    }

    private static void ExpectFailure(Action action, Recovery recovery)
    {
        try
        {
            action();
            throw new InvalidOperationException("Expected translation validation to fail.");
        }
        catch (TranslationException failure)
        {
            Equal(recovery, failure.Recovery, "Text recovery");
        }
    }

    private static void Equal<T>(T expected, T actual, string label)
    {
        if (!Equals(expected, actual))
            throw new InvalidOperationException(label);
    }

    private static HttpResponseMessage Reply(int status, string body) => new((HttpStatusCode)status)
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json")
    };

    private sealed class Stub(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            send(request, cancellationToken);
    }
}
