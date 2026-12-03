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
    /// Asks for DELETE access while sharing everything: that only fails with a sharing
    /// violation when someone holds the path without FILE_SHARE_DELETE, i.e. it is locked.
    /// </summary>
    internal static LockState Check(string path)
    {
        var isDir = Directory.Exists(path);
        if (!isDir && !File.Exists(path))
        {
            return LockState.Missing;
        }

        using var handle = Native.CreateFile(path, Native.DeleteAccess, Native.ShareAll, 0,
            Native.OpenExisting, isDir ? Native.BackupSemantics : 0, 0);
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

    /// <summary>Opens <paramref name="path"/> so that nobody else can write, rename or delete it.</summary>
    /// <remarks>
    /// Needs real read access (GENERIC_READ, i.e. list-directory for folders): a handle that only has
    /// FILE_READ_ATTRIBUTES does not take part in share-mode checks and would lock nothing.
    /// </remarks>
    internal static SafeFileHandle Hold(string path, ShareMode share, out int error)
    {
        var isDir = Directory.Exists(path);
        var handle = Native.CreateFile(path,
            Native.GenericRead,
            share == ShareMode.Read ? Native.ShareRead : 0,
            0, Native.OpenExisting, isDir ? Native.BackupSemantics : 0, 0);
        error = handle.IsInvalid ? Marshal.GetLastPInvokeError() : 0;
        return handle;
    }
}
