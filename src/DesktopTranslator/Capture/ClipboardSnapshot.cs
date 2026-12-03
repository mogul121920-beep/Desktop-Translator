using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace DesktopTranslator;

internal sealed class ClipboardSnapshot : IDisposable
{
    private const uint MaxMemoryBytes = 96 * 1024 * 1024;
    // OLE virtual files and live object pointers cannot be recreated from a flat clipboard copy.
    private static readonly HashSet<string> OwnerDependentFormats = new(StringComparer.OrdinalIgnoreCase)
    {
        "FileContents", "FileGroupDescriptor", "FileGroupDescriptorW",
        "Embedded Object", "Embed Source", "Link Source", "ObjectLink", "OwnerLink"
    };

    private readonly List<(uint Format, nint Handle)> _data = [];

    // Capture and restore are called only while the clipboard is locked by this application.
    internal static ClipboardSnapshot? Capture() => Capture(out _);

    internal static ClipboardSnapshot? Capture(out ClipboardBackupProblem problem)
    {
        problem = ClipboardBackupProblem.Unavailable;
        var snapshot = new ClipboardSnapshot();
        bool captured = false;
        try
        {
            uint format = 0;
            nuint bytes = 0;
            bool skippedBrokerData = false;
            var formatName = new StringBuilder(128);
            while ((format = ClipboardNative.EnumClipboardFormats(format)) != 0)
            {
                if (format is >= 0xC000 and <= 0xFFFF)
                {
                    if (ClipboardNative.GetClipboardFormatName(format, formatName, formatName.Capacity) == 0)
                        return null;

                    string name = formatName.ToString();
                    if (name is "Ole Private Data" or "DataObject")
                    {
                        // These refer to the current OLE owner, not to durable clipboard content.
                        skippedBrokerData = true;
                        continue;
                    }
                    if (OwnerDependentFormats.Contains(name))
                    {
                        problem = ClipboardBackupProblem.OwnerDependent;
                        return null;
                    }
                    // Win32 registered clipboard formats are HGLOBAL. Check the actual
                    // handle and duplicate its bytes instead of guessing by format name.
                }
                else if (format is not (1 or 2 or 7 or 8 or 9 or 13 or 15 or 16 or 17))
                {
                    problem = ClipboardBackupProblem.OwnerDependent;
                    return null;
                }

                nint original = ClipboardNative.GetClipboardData(format);
                if (original == 0)
                    return null;

                if (format is not (ClipboardNative.Bitmap or ClipboardNative.Palette))
                {
                    nuint size = ClipboardNative.GlobalSize(original);
                    if (size == 0)
                        return null;
                    if (size > MaxMemoryBytes - bytes)
                    {
                        problem = ClipboardBackupProblem.TooLarge;
                        return null;
                    }
                    bytes += size;
                }

                nint duplicate = ClipboardNative.OleDuplicateData(original, (ushort)format, 0);
                if (duplicate == 0)
                    return null;

                snapshot._data.Add((format, duplicate));
            }

            captured = Marshal.GetLastWin32Error() == 0 && (!skippedBrokerData || snapshot._data.Count > 0);
            if (captured)
                problem = ClipboardBackupProblem.None;
            return captured ? snapshot : null;
        }
        finally
        {
            if (!captured)
                snapshot.Dispose();
        }
    }

    internal bool Restore()
    {
        if (!ClipboardNative.EmptyClipboard())
            return false;

        bool complete = true;
        for (int i = 0; i < _data.Count; i++)
        {
            var (format, handle) = _data[i];
            if (ClipboardNative.SetClipboardData(format, handle) != 0)
                _data[i] = (format, 0); // Windows owns the handle after a successful transfer.
            else
                complete = false;
        }
        return complete;
    }

    internal static string? ReadText()
    {
        nint handle = ClipboardNative.GetClipboardData(ClipboardNative.UnicodeText);
        if (handle == 0)
            return null;

        nuint length = ClipboardNative.GlobalSize(handle) / sizeof(char);
        int count = (int)Math.Min(length, (nuint)(TranslationText.MaxLength + 1));
        nint buffer = ClipboardNative.GlobalLock(handle);
        if (buffer == 0)
            return null;

        try
        {
            string text = Marshal.PtrToStringUni(buffer, count) ?? "";
            int terminator = text.IndexOf('\0');
            return terminator >= 0 ? text[..terminator] : text;
        }
        finally
        {
            ClipboardNative.GlobalUnlock(handle);
        }
    }

    public void Dispose()
    {
        foreach (var (format, handle) in _data)
        {
            if (handle == 0)
                continue;
            if (format is ClipboardNative.Bitmap or ClipboardNative.Palette)
                ClipboardNative.DeleteObject(handle);
            else
                ClipboardNative.GlobalFree(handle);
        }
        _data.Clear();
    }
}

internal enum ClipboardBackupProblem
{
    None, Unavailable, TooLarge, OwnerDependent
}
