using System;
using System.Runtime.InteropServices;
using System.Text;

namespace DesktopTranslator;

internal static class ClipboardNative
{
    internal const uint Bitmap = 2;
    internal const uint Palette = 9;
    internal const uint UnicodeText = 13;

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool OpenClipboard(nint owner);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool CloseClipboard();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool EmptyClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    internal static extern uint EnumClipboardFormats(uint previous);

    [DllImport("user32.dll")]
    internal static extern uint GetClipboardSequenceNumber();

    [DllImport("user32.dll")]
    internal static extern nint GetClipboardOwner();

    [DllImport("user32.dll")]
    internal static extern nint GetClipboardData(uint format);

    [DllImport("user32.dll")]
    internal static extern nint SetClipboardData(uint format, nint data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    internal static extern int GetClipboardFormatName(uint format, StringBuilder name, int capacity);

    [DllImport("ole32.dll")]
    internal static extern nint OleDuplicateData(nint data, ushort format, uint flags);

    [DllImport("kernel32.dll")]
    internal static extern nuint GlobalSize(nint memory);

    [DllImport("kernel32.dll")]
    internal static extern nint GlobalLock(nint memory);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GlobalUnlock(nint memory);

    [DllImport("kernel32.dll")]
    internal static extern nint GlobalFree(nint memory);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool DeleteObject(nint handle);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);

    [DllImport("user32.dll")]
    private static extern uint SendInput(uint count, [In] Input[] inputs, int inputSize);

    internal static bool KeysReleased()
    {
        // Wait for Alt+T, the selection drag, other modifiers and C before injecting a copy shortcut.
        foreach (int key in new[] { 0x01, 0x10, 0x11, 0x12, 0x5B, 0x5C, 0x54, 0x43 })
        {
            if (GetAsyncKeyState(key) < 0)
                return false;
        }
        return true;
    }

    internal static bool SendCopy()
    {
        const ushort control = 0xA2;
        const ushort c = 0x43;
        var inputs = new[] { Key(control), Key(c), Key(c, up: true), Key(control, up: true) };
        int size = Marshal.SizeOf<Input>();
        uint count = SendInput((uint)inputs.Length, inputs, size);
        if (count > 0 && count < inputs.Length)
        {
            // Release any keys from a partially inserted sequence.
            var release = count == 2 ? new[] { Key(c, up: true), Key(control, up: true) } : new[] { Key(control, up: true) };
            SendInput((uint)release.Length, release, size);
        }
        return count >= 2; // The C key-down can trigger a copy even if a key-up was rejected.
    }

    private static Input Key(ushort key, bool up = false) =>
        new() { Type = 1, Data = new() { Key = new() { VirtualKey = key, Flags = up ? 2u : 0u } } };

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        internal uint Type;
        internal InputData Data;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputData
    {
        [FieldOffset(0)] internal KeyInput Key;
        [FieldOffset(0)] internal MouseInput Mouse;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyInput
    {
        internal ushort VirtualKey;
        internal ushort Scan;
        internal uint Flags;
        internal uint Time;
        internal nuint ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        internal int X;
        internal int Y;
        internal uint MouseData;
        internal uint Flags;
        internal uint Time;
        internal nuint ExtraInfo;
    }
}
