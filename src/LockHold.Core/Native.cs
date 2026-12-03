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
    internal const int ErrorAccessDenied = 5;
    internal const int ErrorSharingViolation = 32;

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    internal static partial SafeFileHandle CreateFile(
        string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);
}
