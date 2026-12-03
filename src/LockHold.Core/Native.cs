using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace LockHold;

internal static partial class Native
{
    internal const uint GenericRead = 0x80000000;
    internal const uint DeleteAccess = 0x10000;
    internal const uint ShareRead = 1;
    internal const uint ShareAll = 7;
    internal const uint OpenExisting = 3;
    internal const uint BackupSemantics = 0x02000000;
    internal const uint OpenReparsePoint = 0x00200000;
    internal const uint InvalidFileAttributes = 0xFFFFFFFF;
    internal const uint AttributeDirectory = 0x10;
    internal const uint AttributeReparsePoint = 0x400;
    internal const int ErrorAccessDenied = 5;
    internal const int ErrorSharingViolation = 32;
    internal const int WmDropFiles = 0x0233;
    internal const int WmCopyData = 0x004A;
    internal const int WmCopyGlobalData = 0x0049;
    internal const uint MsgFltAllow = 1;

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    internal static partial SafeFileHandle CreateFile(
        string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", EntryPoint = "GetFileAttributesW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    internal static partial uint GetFileAttributes(string name);

    /// <summary>Extended-length form so paths over MAX_PATH work: C:\x → \\?\C:\x, \\srv\s → \\?\UNC\srv\s.</summary>
    internal static string ToExtended(string path) =>
        path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path
        : path.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + path[2..]
        : @"\\?\" + path;

    /// <summary>Attributes of the path itself (a junction/symlink is not followed); null when it does not exist.</summary>
    internal static uint? Attributes(string path)
    {
        var a = GetFileAttributes(ToExtended(path));
        return a == InvalidFileAttributes ? null : a;
    }
}

/// <summary>Old-style shell drag and drop (WM_DROPFILES), the only kind that reaches an elevated window.</summary>
internal static partial class ShellDrop
{
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("shell32.dll")]
    internal static partial void DragAcceptFiles(nint hwnd, [MarshalAs(UnmanagedType.Bool)] bool accept);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("shell32.dll", EntryPoint = "DragQueryFileW", StringMarshalling = StringMarshalling.Utf16)]
    internal static partial uint DragQueryFile(nint hDrop, uint index, [Out] char[]? file, uint size);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("shell32.dll")]
    internal static partial void DragFinish(nint hDrop);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool ChangeWindowMessageFilterEx(nint hwnd, uint message, uint action, nint changeInfo);

    /// <summary>Lets Explorer (medium integrity) drop files onto <paramref name="hwnd"/> even when we run elevated.</summary>
    internal static void Enable(nint hwnd)
    {
        foreach (var msg in new[] { Native.WmDropFiles, Native.WmCopyData, Native.WmCopyGlobalData })
        {
            _ = ChangeWindowMessageFilterEx(hwnd, (uint)msg, Native.MsgFltAllow, 0);
        }

        DragAcceptFiles(hwnd, accept: true);
    }

    internal static List<string> Files(nint hDrop)
    {
        var result = new List<string>();
        try
        {
            var count = DragQueryFile(hDrop, 0xFFFFFFFF, null, 0);
            for (uint i = 0; i < count; i++)
            {
                var len = DragQueryFile(hDrop, i, null, 0);
                var buffer = new char[len + 1];
                _ = DragQueryFile(hDrop, i, buffer, len + 1);
                result.Add(new string(buffer, 0, (int)len));
            }
        }
        finally
        {
            DragFinish(hDrop);
        }

        return result;
    }
}
