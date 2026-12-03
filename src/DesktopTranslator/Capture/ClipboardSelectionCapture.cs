using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace DesktopTranslator;

internal sealed class ClipboardSelectionCapture
{
    private static readonly HashSet<string> SupportedProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "msedge", "chrome", "firefox", "brave", "vivaldi", "opera",
        "Acrobat", "AcroRd32", "FoxitPDFReader", "FoxitPhantomPDF", "PDFXEdit", "PDFXEdit64", "SumatraPDF", "Zotero", "wpspdf"
    };

    private static readonly HashSet<string> ChromiumBrowsers = new(StringComparer.OrdinalIgnoreCase)
    {
        "msedge", "chrome", "brave", "vivaldi", "opera"
    };

    private Task<SelectionResult?>? _pending;

    internal static bool IsChromiumBrowser(nint source)
    {
        NativeMethods.GetWindowThreadProcessId(source, out uint processId);
        return IsSupported(processId, ChromiumBrowsers);
    }

    internal async Task<SelectionResult?> TryCopyAsync(nint source, nint clipboardWindow, CancellationToken token)
    {
        if (_pending is { IsCompleted: false })
            return new SelectionResult(null, "剪贴板仍在处理上一次取词。");

        using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(1500);
        CancellationToken workerToken = budget.Token;
        var pending = Task.Run(() => TryCopy(source, clipboardWindow, workerToken));
        _pending = pending;
        try
        {
            return await pending.WaitAsync(workerToken);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            return new SelectionResult(null, "自动取词等待超时，请重试。");
        }
    }

    internal Task WaitForCompletionAsync() => _pending is { } pending ? pending : Task.CompletedTask;

    internal static bool IsReader(nint source)
    {
        NativeMethods.GetWindowThreadProcessId(source, out uint processId);
        return IsSupported(processId);
    }

    private static SelectionResult? TryCopy(nint source, nint clipboardWindow, CancellationToken token)
    {
        NativeMethods.GetWindowThreadProcessId(source, out uint sourceProcess);
        if (clipboardWindow == 0 || !IsSupported(sourceProcess))
            return null;

        long releaseDeadline = Environment.TickCount64 + 500;
        while (!ClipboardNative.KeysReleased() && !token.IsCancellationRequested
               && NativeMethods.GetForegroundWindow() == source && Environment.TickCount64 < releaseDeadline)
        {
            Thread.Sleep(12);
        }

        if (token.IsCancellationRequested || NativeMethods.GetForegroundWindow() != source)
            return new(null, SelectionCapture.WindowChanged);
        if (!ClipboardNative.KeysReleased())
            return new(null, "请松开热键后重新取词。");

        if (!OpenBriefly(clipboardWindow))
            return new(null, "剪贴板正忙，请重试。");

        ClipboardSnapshot? snapshot;
        ClipboardStamp before;
        ClipboardBackupProblem backupProblem;
        try
        {
            snapshot = ClipboardSnapshot.Capture(out backupProblem);
            before = ClipboardStamp.Read();
        }
        finally
        {
            ClipboardNative.CloseClipboard();
        }

        using (snapshot)
        {
            if (snapshot is null)
                return new(null, backupProblem switch
                {
                    ClipboardBackupProblem.TooLarge => "剪贴板内容太大，原内容未改动。请手动复制并粘贴选区。",
                    ClipboardBackupProblem.OwnerDependent => "剪贴板里有无法备份的特殊对象，原内容未改动。请手动复制并粘贴选区。",
                    _ => "暂时无法备份剪贴板，原内容未改动。请重试或手动粘贴。"
                });

            if (token.IsCancellationRequested || NativeMethods.GetForegroundWindow() != source)
                return new(null, SelectionCapture.WindowChanged);
            if (!ClipboardNative.KeysReleased() || ClipboardStamp.Read() != before)
                return new(null, "键盘或剪贴板状态发生变化，请重新取词。");
            if (!ClipboardNative.SendCopy())
                return new(null, "当前应用无法自动复制选区。");

            // After issuing Ctrl+C, finish restoration even if translation is canceled.
            long copyDeadline = Environment.TickCount64 + 700;
            while (Environment.TickCount64 < copyDeadline)
            {
                if (ClipboardStamp.Read() != before && ClipboardNative.OpenClipboard(clipboardWindow))
                {
                    try
                    {
                        ClipboardStamp current = ClipboardStamp.Read();
                        if (current != before)
                        {
                            NativeMethods.GetWindowThreadProcessId(current.Owner, out uint copiedBy);
                            if (copiedBy != sourceProcess)
                                return new(null, "剪贴板已由其他来源更新，请重新取词。");

                            // Rendering a delayed clipboard format can advance the sequence.
                            // A change of owner alone does not establish that the text is new.
                            var result = ReadChangedSelection(snapshot, source, before.Sequence);
                            if (result is not null)
                                return result;
                        }
                    }
                    finally
                    {
                        ClipboardNative.CloseClipboard();
                    }
                }
                Thread.Sleep(12);
            }

            return new(null, "当前应用没有复制出选中内容。");
        }
    }

    private static SelectionResult? ReadChangedSelection(ClipboardSnapshot snapshot, nint source, uint before)
    {
        string? text;
        bool changed;
        bool restored = false;
        try
        {
            text = ClipboardSnapshot.ReadText();
        }
        finally
        {
            uint after = ClipboardNative.GetClipboardSequenceNumber();
            changed = after != before && after != 0;
            if (changed)
                restored = snapshot.Restore();
        }

        if (!changed)
            return null;
        if (!restored)
            return new(null, "剪贴板未能完整还原，请核对后重试。");
        if (NativeMethods.GetForegroundWindow() != source)
            return new(null, SelectionCapture.WindowChanged);
        if (string.IsNullOrWhiteSpace(text))
            return new(null, SelectionCapture.NoSelection);
        if (text.Length > TranslationText.MaxLength)
            return new(null, TranslationText.TooLong);

        return new(text, null);
    }

    private static bool OpenBriefly(nint clipboardWindow)
    {
        for (int attempt = 0; attempt < 4; attempt++)
        {
            if (ClipboardNative.OpenClipboard(clipboardWindow))
                return true;
            Thread.Sleep(12);
        }
        return false;
    }

    private static bool IsSupported(uint processId, HashSet<string>? allowed = null)
    {
        if (processId == 0)
            return false;

        try
        {
            using var process = Process.GetProcessById((int)processId);
            return (allowed ?? SupportedProcesses).Contains(process.ProcessName);
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or Win32Exception)
        {
            return false;
        }
    }

    private readonly record struct ClipboardStamp(uint Sequence, nint Owner)
    {
        internal static ClipboardStamp Read() =>
            new(ClipboardNative.GetClipboardSequenceNumber(), ClipboardNative.GetClipboardOwner());
    }
}
