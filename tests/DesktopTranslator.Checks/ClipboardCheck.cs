using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Interop;
using DesktopTranslator;

internal static class ClipboardCheck
{
    internal static void Run()
    {
        using var owner = new HwndSource(new HwndSourceParameters("Clipboard fixture")
        {
            ParentWindow = new nint(-3), WindowStyle = 0
        });
        Require(ClipboardNative.OpenClipboard(owner.Handle), "Open clipboard for the opt-in check");
        try
        {
            using var userClipboard = ClipboardSnapshot.Capture();
            Require(userClipboard is not null, "Current clipboard cannot be safely backed up. No changes were made");
            try
            {
                VerifySnapshot();
            }
            finally
            {
                Require(userClipboard!.Restore(), "Restore the pre-test clipboard before releasing the lock");
            }
        }
        finally
        {
            ClipboardNative.CloseClipboard();
        }

        Console.WriteLine("Passed: Win32 clipboard snapshot and restore for text, HTML, bitmap, new registered formats, and owner-dependent format protection.");
    }

    private static void VerifySnapshot()
    {
        const string original = "Synthetic clipboard baseline";
        uint html = RegisterClipboardFormat("HTML Format");
        uint webp = RegisterClipboardFormat("image/webp");
        uint screenshot = RegisterClipboardFormat("WeChatScreenshotFormat");
        uint captureStatus = RegisterClipboardFormat("application/x-capturer-status");
        Require(html != 0 && webp != 0 && screenshot != 0 && captureStatus != 0, "Register HTML and screenshot formats");
        Require(ClipboardNative.EmptyClipboard(), "Reset test clipboard");
        WriteText(original);
        WriteBytes(html, Encoding.UTF8.GetBytes("<b>Synthetic baseline</b>\0"));
        WriteBytes(webp, [1, 2, 3]);
        WriteBytes(screenshot, [4, 5, 6]);
        WriteBytes(captureStatus, [7, 8, 9]);

        string[] richFormats =
        [
            "UniformResourceLocatorW", "UniformResourceLocator", "Link Preview Format", "Titled Hyperlink Format",
            "WeChat_RichEdit_Format", "QQ_Unicode_RichEdit_Format", "x-application-mimetype-xwechat",
            "DesktopTranslator.NewThirdPartyFormat"
        ];
        uint[] richIds = new uint[richFormats.Length];
        for (int i = 0; i < richIds.Length; i++)
        {
            richIds[i] = RegisterClipboardFormat(richFormats[i]);
            Require(richIds[i] != 0, "Register related clipboard format");
            WriteBytes(richIds[i], [(byte)(17 + i), 0x42, 0x8B]);
        }

        var bitmap = CreateBitmap(2, 2, 1, 32, 0);
        Require(bitmap != 0 && ClipboardNative.SetClipboardData(ClipboardNative.Bitmap, bitmap) != 0, "Set fixture bitmap");

        using var snapshot = ClipboardSnapshot.Capture();
        Require(snapshot is not null, "Snapshot text, HTML, and image formats");
        Require(ClipboardNative.EmptyClipboard(), "Replace fixture clipboard");
        WriteText("Calibration report");
        Require(ClipboardSnapshot.ReadText() == "Calibration report", "Read the new selected PDF text");
        Require(snapshot!.Restore(), "Restore all previous formats");
        Require(ClipboardSnapshot.ReadText() == original, "Restore preexisting text");
        Require(ClipboardNative.GetClipboardData(html) != 0, "Restore rich clipboard data");
        Require(ClipboardNative.GetClipboardData(ClipboardNative.Bitmap) != 0, "Restore bitmap");
        Require(ClipboardNative.GetClipboardData(webp) != 0
            && ClipboardNative.GetClipboardData(screenshot) != 0
            && ClipboardNative.GetClipboardData(captureStatus) != 0, "Restore clipboard screenshot formats");

        for (int i = 0; i < richIds.Length; i++)
        {
            nint handle = ClipboardNative.GetClipboardData(richIds[i]);
            nint data = ClipboardNative.GlobalLock(handle);
            Require(data != 0, "Read restored rich clipboard format");
            try
            {
                Require(Marshal.ReadByte(data) == 17 + i && Marshal.ReadByte(data, 1) == 0x42
                    && Marshal.ReadByte(data, 2) == 0x8B, "Restore rich clipboard payload byte-for-byte");
            }
            finally
            {
                ClipboardNative.GlobalUnlock(handle);
            }
        }

        uint unsupported = RegisterClipboardFormat("FileContents");
        Require(unsupported != 0, "Register an unsupported fixture format");
        WriteBytes(unsupported, [1, 2, 3]);
        using var rejected = ClipboardSnapshot.Capture(out var problem);
        Require(rejected is null && problem == ClipboardBackupProblem.OwnerDependent, "Keep owner-dependent clipboard objects intact");
        Require(ClipboardSnapshot.ReadText() == original, "Leave the original text intact");
    }

    private static void WriteText(string value) =>
        WriteBytes(ClipboardNative.UnicodeText, Encoding.Unicode.GetBytes(value + '\0'));

    private static void WriteBytes(uint format, byte[] bytes)
    {
        nint memory = GlobalAlloc(2, (nuint)bytes.Length);
        Require(memory != 0, "Allocate clipboard memory");
        try
        {
            nint buffer = ClipboardNative.GlobalLock(memory);
            Require(buffer != 0, "Lock clipboard memory");
            try
            {
                Marshal.Copy(bytes, 0, buffer, bytes.Length);
            }
            finally
            {
                ClipboardNative.GlobalUnlock(memory);
            }
            Require(ClipboardNative.SetClipboardData(format, memory) != 0, "Write fixture clipboard format");
            memory = 0;
        }
        finally
        {
            if (memory != 0)
                ClipboardNative.GlobalFree(memory);
        }
    }

    private static void Require(bool condition, string step)
    {
        if (!condition)
            throw new InvalidOperationException($"{step} (Win32 {Marshal.GetLastWin32Error()}).");
    }

    [DllImport("kernel32.dll")]
    private static extern nint GlobalAlloc(uint flags, nuint bytes);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint RegisterClipboardFormat(string name);
    [DllImport("gdi32.dll")]
    private static extern nint CreateBitmap(int width, int height, uint planes, uint bitsPerPixel, nint bits);
}
