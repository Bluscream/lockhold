using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace LockHold;

internal enum LockState
{
    Missing,
    NotLocked,
    Locked,
    NoAccess,
    Error,
}

internal static class LockProbe
{
    /// <summary>
    /// Asks for DELETE access while sharing everything: that only fails with a sharing violation when
    /// someone holds the path without FILE_SHARE_DELETE, i.e. it is locked. Used by tests and the
    /// build smoke test; the UI shows the service's own state instead of probing.
    /// </summary>
    internal static LockState Check(string path)
    {
        if (Native.Attributes(path) is not { } attributes)
        {
            return LockState.Missing;
        }

        using var handle = Native.CreateFile(Native.ToExtended(path), Native.DeleteAccess, Native.ShareAll, 0,
            Native.OpenExisting, Flags(attributes), 0);
        if (!handle.IsInvalid)
        {
            return LockState.NotLocked;
        }

        return Marshal.GetLastPInvokeError() switch
        {
            Native.ErrorSharingViolation => LockState.Locked,
            Native.ErrorAccessDenied => LockState.NoAccess,
            _ => LockState.Error,
        };
    }

    /// <summary>Opens <paramref name="path"/> itself so that nobody else can write, rename or delete it.</summary>
    /// <remarks>
    /// Needs real read access (GENERIC_READ, i.e. list-directory for folders): a handle that only has
    /// FILE_READ_ATTRIBUTES does not take part in share-mode checks and would lock nothing.
    /// FILE_FLAG_OPEN_REPARSE_POINT locks a junction/symlink itself rather than its target.
    /// </remarks>
    internal static SafeFileHandle Hold(string path, ShareMode share, out int error)
    {
        var attributes = Native.Attributes(path) ?? 0;
        var handle = Native.CreateFile(Native.ToExtended(path), Native.GenericRead,
            share == ShareMode.Read ? Native.ShareRead : 0,
            0, Native.OpenExisting, Flags(attributes), 0);
        error = handle.IsInvalid ? Marshal.GetLastPInvokeError() : 0;
        return handle;
    }

    internal static bool IsDirectory(uint attributes) => (attributes & Native.AttributeDirectory) != 0;

    private static uint Flags(uint attributes) =>
        Native.OpenReparsePoint | (IsDirectory(attributes) ? Native.BackupSemantics : 0);
}
