using System.Security.AccessControl;
using System.Security.Principal;

namespace LockHold;

internal static class DataDir
{
    /// <summary>
    /// Creates the config/log dir with SYSTEM and Administrators full control and Users read only,
    /// so a normal user cannot add paths to (or remove paths from) what the SYSTEM service holds.
    /// </summary>
    internal static void EnsureSecured(string path)
    {
        var dir = Directory.CreateDirectory(path);
        var acl = new DirectorySecurity();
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
    }
}
