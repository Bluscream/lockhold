using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;

namespace LockHold;

/// <summary>
/// "Notify" mode, part 1: makes Windows record refused access to a path. A failure audit rule (SACL)
/// for Everyone is added to the path, and the "File System" audit subcategory is set to log failures.
/// Both are backed up first and restored exactly. Only permission refusals produce these events
/// (Security 4656); a sharing violation against a held handle is not logged by Windows.
/// </summary>
internal sealed class AuditGuard(string dataDir, Action<string> log)
{
    // "File System" subcategory, addressed by GUID so it works on localized Windows.
    private const string FileSystemSubcategory = "{0CCE921D-69AE-11D9-BED3-505054503030}";
    private const FileSystemRights Watched =
        FileSystemRights.WriteData | FileSystemRights.AppendData | FileSystemRights.WriteAttributes
        | FileSystemRights.WriteExtendedAttributes | FileSystemRights.Delete | FileSystemRights.DeleteSubdirectoriesAndFiles
        | FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership;

    private static readonly SecurityIdentifier Everyone = new(WellKnownSidType.WorldSid, null);
    private readonly string backupFile = Path.Combine(dataDir, "audit-backup.json");
    private readonly string policyFile = Path.Combine(dataDir, "auditpol-backup.txt");
    private Dictionary<string, string> backups = new(StringComparer.OrdinalIgnoreCase);
    private bool loaded;

    internal ModeResult Apply(IReadOnlyCollection<string> paths)
    {
        EnsureLoaded();
        var wanted = paths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var gone in backups.Keys.Where(p => !wanted.Contains(p)).ToList())
        {
            RestoreSacl(gone);
        }

        var failures = wanted.Select(AddSacl).OfType<string>().ToList();
        SetPolicy(wanted.Count > 0);
        return failures.Count == 0
            ? new ModeResult(ModeNames.Notify, true, wanted.Count == 0 ? "not needed" : "refused access is recorded")
            : new ModeResult(ModeNames.Notify, false, failures[0]);
    }

    private string? AddSacl(string path)
    {
        try
        {
            if (Native.Attributes(path) is null)
            {
                return null;   // not there yet; the mode result of the entry already says so elsewhere
            }

            var security = Read(path);
            if (security.GetAuditRules(true, false, typeof(SecurityIdentifier)).Cast<FileSystemAuditRule>()
                .Any(r => Everyone.Equals(r.IdentityReference) && r.AuditFlags.HasFlag(AuditFlags.Failure) && (r.FileSystemRights & Watched) == Watched))
            {
                return null;
            }

            if (!backups.ContainsKey(path))
            {
                backups[path] = security.GetSecurityDescriptorSddlForm(AccessControlSections.Audit);
                Save();
            }

            var inherit = Directory.Exists(path) ? InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit : InheritanceFlags.None;
            security.AddAuditRule(new FileSystemAuditRule(Everyone, Watched, inherit, PropagationFlags.None, AuditFlags.Failure));
            Write(path, security);
            log($"notify: auditing refused access on {path}");
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PrivilegeNotHeldException or InvalidOperationException)
        {
            return $"{path}: {ex.Message}";
        }
    }

    private void RestoreSacl(string path)
    {
        try
        {
            if (Native.Attributes(path) is not null)
            {
                var security = Read(path);
                security.SetSecurityDescriptorSddlForm(backups[path], AccessControlSections.Audit);
                Write(path, security);
            }

            _ = backups.Remove(path);
            Save();
            log($"notify: original audit settings restored on {path}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PrivilegeNotHeldException or InvalidOperationException)
        {
            log($"notify: restoring audit settings on {path} failed, will retry: {ex.Message}");
        }
    }

    /// <summary>Turns on failure auditing for "File System" (remembering the previous setting) or restores it.</summary>
    private void SetPolicy(bool needed)
    {
        var auditpol = Path.Combine(Environment.SystemDirectory, "auditpol.exe");
        if (needed && !File.Exists(policyFile))
        {
            var (code, output) = ExternalTool.Run(auditpol, ["/get", $"/subcategory:{FileSystemSubcategory}", "/r"], TimeSpan.FromSeconds(30));
            var setting = code == 0 ? output.Split('\n').Select(l => l.Split(',')).LastOrDefault(c => c.Length > 4)?[4].Trim() ?? string.Empty : string.Empty;
            File.WriteAllText(policyFile, setting);
            var success = setting.Contains("Success", StringComparison.OrdinalIgnoreCase) ? "enable" : "disable";
            _ = ExternalTool.Run(auditpol, ["/set", $"/subcategory:{FileSystemSubcategory}", $"/success:{success}", "/failure:enable"], TimeSpan.FromSeconds(30));
            log($"notify: file system failure auditing on (was \"{setting}\")");
        }
        else if (!needed && File.Exists(policyFile))
        {
            var setting = File.ReadAllText(policyFile);
            var success = setting.Contains("Success", StringComparison.OrdinalIgnoreCase) ? "enable" : "disable";
            var failure = setting.Contains("Failure", StringComparison.OrdinalIgnoreCase) ? "enable" : "disable";
            _ = ExternalTool.Run(auditpol, ["/set", $"/subcategory:{FileSystemSubcategory}", $"/success:{success}", $"/failure:{failure}"], TimeSpan.FromSeconds(30));
            File.Delete(policyFile);
            log($"notify: file system auditing restored to \"{setting}\"");
        }
    }

    private static FileSystemSecurity Read(string path) =>
        Directory.Exists(path)
            ? new DirectoryInfo(path).GetAccessControl(AccessControlSections.Audit)
            : new FileInfo(path).GetAccessControl(AccessControlSections.Audit);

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

    private void EnsureLoaded()
    {
        if (loaded)
        {
            return;
        }

        loaded = true;
        try
        {
            if (File.Exists(backupFile))
            {
                backups = new Dictionary<string, string>(
                    JsonSerializer.Deserialize(File.ReadAllText(backupFile), ProtectionJson.Default.DictionaryStringString) ?? [],
                    StringComparer.OrdinalIgnoreCase);
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            log($"notify: audit backup unreadable, starting fresh: {ex.Message}");
        }
    }

    private void Save() => File.WriteAllText(backupFile, JsonSerializer.Serialize(backups, ProtectionJson.Default.DictionaryStringString));
}
