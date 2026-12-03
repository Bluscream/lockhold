using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;

namespace LockHold;

/// <summary>
/// "Deny permissions" mode: adds a deny ACE for Everyone (write data / add files, append / add
/// subfolders, attributes, extended attributes, delete, delete children, take ownership). The original
/// security descriptor is saved before the first change and restored exactly when the mode is removed.
/// WRITE_DAC is deliberately not denied, so an administrator (and this service) can always undo it.
/// Limitation (verified): whoever has "delete child" on the parent folder can still delete the path,
/// a deny on the object itself does not override that; combine with "In use" to block deletion.
/// </summary>
internal sealed class AclGuard(string backupFile, Action<string> log)
{
    private const FileSystemRights Denied =
        FileSystemRights.WriteData | FileSystemRights.AppendData | FileSystemRights.WriteAttributes
        | FileSystemRights.WriteExtendedAttributes | FileSystemRights.Delete | FileSystemRights.DeleteSubdirectoriesAndFiles
        | FileSystemRights.TakeOwnership;

    // Only the DACL is touched and restored: the owner never changes, and setting an arbitrary owner
    // back (e.g. TrustedInstaller) would need SeRestorePrivilege.
    private const AccessControlSections Sections = AccessControlSections.Access;
    private static readonly SecurityIdentifier Everyone = new(WellKnownSidType.WorldSid, null);
    private readonly Dictionary<string, string> backups = Load(backupFile);

    internal IEnumerable<string> ProtectedPaths => backups.Keys;

    internal bool IsGuarded(string path) => backups.ContainsKey(path);

    /// <param name="inheritToContents">Folders only: the deny rule is inherited by everything inside.</param>
    internal ModeResult Apply(string path, bool inheritToContents = false)
    {
        try
        {
            if (Native.Attributes(path) is not { } attributes)
            {
                return new ModeResult(ModeNames.DenyAcl, false, "path does not exist (yet)");
            }

            var inherit = inheritToContents && LockProbe.IsDirectory(attributes)
                ? InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit
                : InheritanceFlags.None;
            var scope = inherit == InheritanceFlags.None ? "deny rule" : "deny rule (also on contents)";
            var security = Read(path);
            if (HasDeny(security, inherit))
            {
                return new ModeResult(ModeNames.DenyAcl, true, $"{scope} in place");
            }

            if (!backups.ContainsKey(path))
            {
                backups[path] = security.GetSecurityDescriptorSddlForm(Sections);
                Save();
            }

            // Replace a rule with the other inheritance setting (the user toggled "contents too").
            foreach (var flags in new[] { InheritanceFlags.None, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit })
            {
                _ = security.RemoveAccessRule(new FileSystemAccessRule(Everyone, Denied, flags, PropagationFlags.None, AccessControlType.Deny));
            }

            security.AddAccessRule(new FileSystemAccessRule(Everyone, Denied, inherit, PropagationFlags.None, AccessControlType.Deny));
            Write(path, security);
            log($"permissions: {scope} added on {path}");
            return new ModeResult(ModeNames.DenyAcl, true, $"{scope} added");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return new ModeResult(ModeNames.DenyAcl, false, ex.Message);
        }
    }

    /// <summary>Restores the saved security descriptor and forgets the backup.</summary>
    internal void Restore(string path)
    {
        if (!backups.TryGetValue(path, out var sddl))
        {
            return;
        }

        try
        {
            if (Native.Attributes(path) is not null)
            {
                var security = Read(path);
                security.SetSecurityDescriptorSddlForm(sddl, Sections);
                Write(path, security);
                log($"permissions: original ACL restored on {path}");
            }

            _ = backups.Remove(path);
            Save();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            log($"permissions: restoring {path} failed, will retry: {ex.Message}");
        }
    }

    private static bool HasDeny(FileSystemSecurity security, InheritanceFlags inherit) =>
        security.GetAccessRules(true, false, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>()
            .Any(r => r.AccessControlType == AccessControlType.Deny && Everyone.Equals(r.IdentityReference)
                      && (r.FileSystemRights & Denied) == Denied && r.InheritanceFlags == inherit);

    private static FileSystemSecurity Read(string path) =>
        Directory.Exists(path)
            ? new DirectoryInfo(path).GetAccessControl(Sections)
            : new FileInfo(path).GetAccessControl(Sections);

    private static void Write(string path, FileSystemSecurity security)
    {
        switch (security)
        {
            case DirectorySecurity ds:
                new DirectoryInfo(path).SetAccessControl(ds);
                break;
            case FileSecurity fs:
                new FileInfo(path).SetAccessControl(fs);
                break;
        }
    }

    private static Dictionary<string, string> Load(string file)
    {
        try
        {
            return File.Exists(file)
                ? new Dictionary<string, string>(
                    JsonSerializer.Deserialize(File.ReadAllText(file), ProtectionJson.Default.DictionaryStringString) ?? [],
                    StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }
    }

    private void Save() =>
        File.WriteAllText(backupFile, JsonSerializer.Serialize(backups, ProtectionJson.Default.DictionaryStringString));
}
