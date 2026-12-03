using System.Security.AccessControl;
using System.Security.Principal;

namespace LockHold;

internal static class DataDir
{
    private static readonly SecurityIdentifier Administrators = new(WellKnownSidType.BuiltinAdministratorsSid, null);

    /// <summary>
    /// Makes the config/log dir trustworthy before the SYSTEM service reads it: not a junction or
    /// symlink, owned by Administrators, SYSTEM and Administrators full control, Users read only,
    /// and every existing file inherits exactly that. Without the owner reset a user who pre-created
    /// the folder could re-grant themselves write and decide what SYSTEM locks.
    /// </summary>
    internal static void EnsureSecured(string path)
    {
        var dir = Directory.CreateDirectory(path);
        if (dir.LinkTarget is not null || dir.Attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            throw new InvalidOperationException($"refusing to use {path}: it is a junction or symlink");
        }

        var acl = new DirectorySecurity();
        acl.SetOwner(Administrators);
        acl.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        const InheritanceFlags inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        foreach (var (sid, rights) in new[]
        {
            (WellKnownSidType.LocalSystemSid, FileSystemRights.FullControl),
            (WellKnownSidType.BuiltinAdministratorsSid, FileSystemRights.FullControl),
            (WellKnownSidType.BuiltinUsersSid, FileSystemRights.ReadAndExecute),
        })
        {
            acl.AddAccessRule(new(new SecurityIdentifier(sid, null), rights, inherit, PropagationFlags.None, AccessControlType.Allow));
        }

        dir.SetAccessControl(acl);
        foreach (var entry in dir.EnumerateFileSystemInfos())
        {
            ResetToInherited(entry);
        }
    }

    private static void ResetToInherited(FileSystemInfo entry)
    {
        if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            throw new InvalidOperationException($"refusing to use {entry.FullName}: it is a junction or symlink");
        }

        switch (entry)
        {
            case FileInfo file:
                var fs = new FileSecurity();
                fs.SetOwner(Administrators);
                fs.SetAccessRuleProtection(isProtected: false, preserveInheritance: false);
                file.SetAccessControl(fs);
                break;
            case DirectoryInfo sub:
                var ds = new DirectorySecurity();
                ds.SetOwner(Administrators);
                ds.SetAccessRuleProtection(isProtected: false, preserveInheritance: false);
                sub.SetAccessControl(ds);
                break;
        }
    }
}
