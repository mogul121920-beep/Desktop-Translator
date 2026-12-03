using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Automation;

namespace DesktopTranslator;

internal readonly record struct SelectionResult(
    string? Text, string? Problem, Rectangle? Bounds = null, bool MayTryCopy = false, bool Restricted = false,
    bool VerifiedWebSelection = false);

internal sealed class SelectionCapture
{
    internal const string NoSelection = "未检测到选中的文字。";
    internal const string WindowChanged = "当前窗口已切换，请重新选择文字。";
    private static readonly TimeSpan WaitLimit = TimeSpan.FromMilliseconds(450);
    private readonly ClipboardSelectionCapture _clipboard = new();
    private Task<SelectionResult>? _pending;

    internal async Task<SelectionResult> CaptureForTranslationAsync(
        nint sourceWindow, Point cursor, nint clipboardWindow, CancellationToken token)
    {
        if (!ClipboardSelectionCapture.IsReader(sourceWindow))
            return await CaptureAsync(sourceWindow, cursor, token);

        var permission = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var automation = CaptureAsync(sourceWindow, cursor, token, permission);
        return await CaptureReaderAsync(automation, permission.Task,
            () => _clipboard.TryCopyAsync(sourceWindow, clipboardWindow, token), token);
    }

    // Reading a text range or its coordinates can stall in a PDF provider.
    // Once focus has been verified, copy promptly and treat UIA as geometry only.
    internal static async Task<SelectionResult> CaptureReaderAsync(
        Task<SelectionResult> automation, Task<bool> permission,
        Func<Task<SelectionResult?>> copy, CancellationToken token)
    {
        await Task.WhenAny(automation, permission).WaitAsync(token);
        if (!permission.IsCompletedSuccessfully || !permission.Result)
        {
            var result = await automation;
            if (result.VerifiedWebSelection && !result.Restricted)
                return result;
            return ConfirmReaderSelection(result with { MayTryCopy = false }, null);
        }

        token.ThrowIfCancellationRequested();
        var copied = await copy();
        var reported = await automation;
        if (reported.Problem == WindowChanged || (reported.Restricted && !reported.MayTryCopy))
            return ConfirmReaderSelection(reported with { MayTryCopy = false }, null);
        return ConfirmReaderSelection(reported with { MayTryCopy = true }, copied);
    }

    internal Task WaitForCompletionAsync() => _clipboard.WaitForCompletionAsync();

    internal static SelectionResult ConfirmReaderSelection(SelectionResult automation, SelectionResult? copied)
    {
        if (!automation.MayTryCopy)
            return new(null, automation.Problem ?? "无法确认阅读器选区，请手动复制并粘贴。");

        if (copied is not { Text: { } source })
            return new(null, copied?.Problem ?? "阅读器没有返回可核实的选区，请手动复制并粘贴。");

        // A provider can return plausible text from a different line. Its coordinates
        // are useful only if it independently reported the same text as the reader.
        string selected = ReaderSelectionText.JoinWrappedProse(source);
        if (string.IsNullOrWhiteSpace(selected))
            return new(null, NoSelection);
        if (selected.Length > TranslationText.MaxLength)
            return new(null, TranslationText.TooLong);

        bool sameSelection = automation.Text is { } reported
            && ReaderSelectionText.JoinWrappedProse(reported).Trim().Equals(selected.Trim(), StringComparison.Ordinal);
        return new(selected, null, sameSelection ? automation.Bounds : null);
    }

    internal async Task<SelectionResult> CaptureAsync(nint sourceWindow, Point cursor, CancellationToken cancellationToken,
        TaskCompletionSource<bool>? copyPermission = null)
    {
        if (_pending is { IsCompleted: false })
            return new(null, "上一次取词仍在等待目标应用。");

        var completion = new TaskCompletionSource<SelectionResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending = completion.Task;

        var worker = new Thread(() =>
        {
            try
            {
                completion.SetResult(ReadSelection(sourceWindow, cursor, copyPermission));
            }
            catch (Exception error)
            {
                completion.SetException(error);
            }
        })
        {
            IsBackground = true,
            Name = "UI Automation"
        };
        worker.SetApartmentState(ApartmentState.MTA);
        worker.Start();

        try
        {
            return await _pending.WaitAsync(WaitLimit, cancellationToken);
        }
        catch (TimeoutException)
        {
            // The provider may still be running. Do not start a second call until it returns.
            return new(null, "当前应用的取词响应超时。");
        }
        catch (Exception error) when (ProviderUnavailable(error))
        {
            return new(null, "当前控件暂时无法读取选区。");
        }
    }

    private static SelectionResult ReadSelection(nint sourceWindow, Point cursor,
        TaskCompletionSource<bool>? copyPermission)
    {
        if (sourceWindow == 0 || NativeMethods.GetForegroundWindow() != sourceWindow)
            return new(null, WindowChanged);

        AutomationElement? focus = AutomationElement.FocusedElement;
        if (copyPermission is not null)
        {
            var guard = CheckReaderFocus(focus, sourceWindow);
            copyPermission.TrySetResult(guard.MayTryCopy);
            if (!guard.MayTryCopy)
            {
                if (!guard.Restricted && guard.Problem != WindowChanged
                    && ClipboardSelectionCapture.IsChromiumBrowser(sourceWindow))
                    return TryReadBrowserSelection(sourceWindow, cursor) ?? guard;
                return guard;
            }
        }

        var result = ReadElement(focus, sourceWindow);

        if (result.Text is null && !result.Restricted && NativeMethods.IsInsideWindow(sourceWindow, cursor))
        {
            try
            {
                var hit = AutomationElement.FromPoint(new System.Windows.Point(cursor.X, cursor.Y));
                var pointed = ReadElement(hit, sourceWindow);
                if (pointed.Text is not null || pointed.Restricted)
                    result = pointed.Restricted && !pointed.MayTryCopy
                        ? pointed
                        : pointed with { MayTryCopy = result.MayTryCopy };
            }
            catch (Exception error) when (ProviderUnavailable(error))
            {
                // The focused control was already checked, so its result is still usable.
            }
        }

        if (NativeMethods.GetForegroundWindow() != sourceWindow)
            return new(null, WindowChanged);

        if (result.Bounds is { } bounds && NativeMethods.GetWindowRect(sourceWindow, out var window))
        {
            var sourceBounds = Rectangle.FromLTRB(window.Left, window.Top, window.Right, window.Bottom);
            var visible = Rectangle.Intersect(sourceBounds, bounds);
            result = result with { Bounds = visible.Width > 0 && visible.Height > 0 ? visible : null };
        }
        return result;
    }

    private static SelectionResult CheckReaderFocus(AutomationElement? element, nint sourceWindow)
    {
        // Check the focused element and its ancestors, not a cursor hit in an unrelated panel.
        // Do not request TextPattern, GetSelection or geometry to authorize copying.
        for (int level = 0; level < 32 && element is not null; level++)
        {
            var current = element.Current;
            if (current.IsPassword)
                return new(null, "安全输入框中的内容无法取词。", Restricted: true);

            nint handle = current.NativeWindowHandle;
            if (handle == sourceWindow)
                return NativeMethods.GetForegroundWindow() == sourceWindow
                    ? new(null, null, MayTryCopy: true)
                    : new(null, WindowChanged);
            if (handle != 0 && !NativeMethods.IsInWindow(sourceWindow, handle))
                break;
            element = TreeWalker.RawViewWalker.GetParent(element);
        }

        return new(null, "无法确认阅读器中的焦点；请手动复制并粘贴选区。");
    }

    // Chromium can expose focus as a native pane rather than the DOM document.
    // In that case never synthesize Ctrl+C: independently verify the focused
    // HTML document and the actual selection geometry under the pointer.
    internal static SelectionResult? TryReadBrowserSelection(nint sourceWindow, Point cursor)
    {
        if (NativeMethods.GetForegroundWindow() != sourceWindow
            || !NativeMethods.IsInsideWindow(sourceWindow, cursor))
            return null;

        var element = AutomationElement.FromPoint(new System.Windows.Point(cursor.X, cursor.Y));
        AutomationElement? document = null;
        for (int level = 0; level < 32 && element is not null; level++)
        {
            var props = element.Current;
            if (props.IsPassword || (document is null && props.ControlType == ControlType.Edit))
                return null;
            if (props.NativeWindowHandle != 0 && !NativeMethods.IsInWindow(sourceWindow, props.NativeWindowHandle))
                return null;

            if (document is null && props.ControlType == ControlType.Document)
            {
                if (!props.HasKeyboardFocus || !IsHtmlDocument(element))
                    return null;
                document = element;
            }

            if (props.NativeWindowHandle == sourceWindow)
            {
                if (document is null
                    || !document.TryGetCurrentPattern(TextPattern.Pattern, out object pattern)
                    || pattern is not TextPattern textPattern)
                    return null;
                var selection = ReadRanges(textPattern, cursor);
                return selection.Text is { } text
                    && document.Current.HasKeyboardFocus
                    && NativeMethods.GetForegroundWindow() == sourceWindow
                    && NativeMethods.IsInsideWindow(sourceWindow, cursor)
                    ? selection with { Text = ReaderSelectionText.JoinWrappedProse(text), MayTryCopy = false, VerifiedWebSelection = true }
                    : null;
            }
            element = TreeWalker.RawViewWalker.GetParent(element);
        }
        return null;
    }

    private static bool IsHtmlDocument(AutomationElement document) =>
        document.TryGetCurrentPattern(ValuePattern.Pattern, out object pattern)
        && pattern is ValuePattern value && IsHtmlDocumentAddress(value.Current.Value);

    internal static bool IsHtmlDocumentAddress(string address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri))
            return false;
        string path = Uri.UnescapeDataString(uri.AbsolutePath).TrimEnd('/');
        if (path.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
            return false;
        return uri.Scheme is "http" or "https" ||
            (uri.IsFile && (path.EndsWith(".html", StringComparison.OrdinalIgnoreCase)
                         || path.EndsWith(".htm", StringComparison.OrdinalIgnoreCase)));
    }

    internal static SelectionResult ReadElement(AutomationElement? element, nint sourceWindow = 0)
    {
        var result = new SelectionResult(null, "当前控件未提供可读取的文字选区。");
        for (int level = 0; level < 8 && element is not null; level++)
        {
            var properties = element.Current;
            nint handle = properties.NativeWindowHandle;
            if (sourceWindow != 0 && handle != 0 && !NativeMethods.IsInWindow(sourceWindow, handle))
                break;

            if (properties.IsPassword)
                return new(null, "安全输入框中的内容无法取词。", Restricted: true);

            result = result with { MayTryCopy = true };
            try
            {
                if (element.TryGetCurrentPattern(TextPattern.Pattern, out object pattern) && pattern is TextPattern textPattern)
                {
                    result = ReadRanges(textPattern);
                    if (result.Text is not null || result.Restricted)
                        return result;
                }
            }
            catch (Exception error) when (ProviderUnavailable(error))
            {
                // A descendant can advertise a text pattern without supporting selections.
            }

            if (sourceWindow != 0 && handle == sourceWindow)
                break;

            try
            {
                element = TreeWalker.RawViewWalker.GetParent(element);
            }
            catch (Exception error) when (ProviderUnavailable(error))
            {
                break;
            }
        }

        return result;
    }

    private static SelectionResult ReadRanges(TextPattern pattern, Point? cursor = null)
    {
        var selection = new StringBuilder();
        Rectangle? bounds = null;
        bool cursorInSelection = false;
        var ranges = pattern.GetSelection();

        if (ranges is null)
            return new(null, NoSelection, MayTryCopy: true);

        foreach (var range in ranges)
        {
            int remaining = TranslationText.MaxLength - selection.Length;
            string part = range.GetText(remaining + 1);
            if (part.Length > remaining)
                return new(null, TranslationText.TooLong, MayTryCopy: true, Restricted: true);

            if (string.IsNullOrWhiteSpace(part))
                continue;

            if (selection.Length > 0)
                selection.Append('\n');
            selection.Append(part);

            if (selection.Length > TranslationText.MaxLength)
                return new(null, TranslationText.TooLong, MayTryCopy: true, Restricted: true);

            bounds = ReadBounds(range, bounds, cursor, ref cursorInSelection);
        }

        return selection.Length == 0 || (cursor.HasValue && !cursorInSelection)
            ? new(null, NoSelection, MayTryCopy: true)
            : new(selection.ToString(), null, bounds, MayTryCopy: true);
    }

    private static Rectangle? ReadBounds(System.Windows.Automation.Text.TextPatternRange range, Rectangle? bounds,
        Point? cursor, ref bool cursorInSelection)
    {
        try
        {
            foreach (var rect in range.GetBoundingRectangles() ?? [])
            {
                if (rect.IsEmpty || !(rect.Width > 0) || !(rect.Height > 0)
                    || !double.IsFinite(rect.Left) || !double.IsFinite(rect.Top)
                    || !double.IsFinite(rect.Right) || !double.IsFinite(rect.Bottom))
                    continue;

                var screen = Rectangle.FromLTRB((int)Math.Floor(rect.Left), (int)Math.Floor(rect.Top),
                    (int)Math.Ceiling(rect.Right), (int)Math.Ceiling(rect.Bottom));
                if (cursor is { } point && Rectangle.Inflate(screen, 6, 3).Contains(point))
                    cursorInSelection = true;
                bounds = bounds is { } previous ? Rectangle.Union(previous, screen) : screen;
            }
        }
        catch (Exception error) when (ProviderUnavailable(error))
        {
            // Some providers expose selected text without usable screen geometry.
        }
        return bounds;
    }

    private static bool ProviderUnavailable(Exception error) =>
        error is ElementNotAvailableException or InvalidOperationException or UnauthorizedAccessException or COMException;
}
