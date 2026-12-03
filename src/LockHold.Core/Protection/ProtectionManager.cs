namespace LockHold;

/// <summary>
/// Applies the non-handle protection modes. Per path: placeholder (before the handle is taken, so the
/// handle holds the placeholder) and deny ACL. System-wide, collected over all entries: the WDAC policy
/// and the Sysmon rule group. Everything an entry no longer wants is undone (ACL restored, path dropped
/// from the policy/rules); a placeholder folder is left in place since it is empty and harmless.
/// </summary>
internal sealed class ProtectionManager
{
    private readonly AclGuard acl;
    private readonly WdacPolicy? wdac;
    private readonly SysmonRules? sysmon;
    private readonly Dictionary<string, List<ModeResult>> results = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="systemWide">False for tests and --console runs: never touch WDAC or Sysmon.</param>
    internal ProtectionManager(string dataDir, Action<string> log, bool systemWide)
    {
        acl = new AclGuard(Path.Combine(dataDir, "acl-backup.json"), log);
        if (systemWide)
        {
            wdac = new WdacPolicy(dataDir, log);
            sysmon = new SysmonRules(dataDir, log);
        }
    }

    internal IReadOnlyList<ModeResult> ResultsFor(string path) =>
        results.TryGetValue(path, out var r) ? r : [];

    /// <summary>Before the handles are reconciled: placeholders and ACLs.</summary>
    internal void ApplyPerPath(LockConfig config)
    {
        results.Clear();
        foreach (var e in config.Entries)
        {
            var list = results[e.Path] = [];
            if (e.Placeholder)
            {
                list.Add(Placeholder.Ensure(e.Path));
            }

            if (e.DenyAcl)
            {
                list.Add(acl.Apply(e.Path));
            }
        }

        var keepAcl = config.Entries.Where(e => e.DenyAcl).Select(e => e.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var path in acl.ProtectedPaths.Where(p => !keepAcl.Contains(p)).ToList())
        {
            acl.Restore(path);
        }
    }

    /// <summary>After the handles: the system-wide policies (they only act when their path set changed).</summary>
    internal void ApplySystemWide(LockConfig config)
    {
        var loadPaths = config.Entries.Where(e => e.BlockLoad).Select(e => e.Path).ToList();
        if (wdac is not null)
        {
            var r = wdac.Apply(loadPaths);
            loadPaths.ForEach(p => results[p].Add(r));
        }
        else
        {
            loadPaths.ForEach(p => results[p].Add(new ModeResult(ModeNames.BlockLoad, false, "only the LockHold service applies App Control policies")));
        }

        var folderEntries = config.Entries.Where(e => e.BlockNewExecutables).ToList();
        var folders = folderEntries.Select(e => FolderOf(e.Path)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (sysmon is not null)
        {
            var r = sysmon.Apply(folders);
            folderEntries.ForEach(e => results[e.Path].Add(r));
        }
        else
        {
            folderEntries.ForEach(e => results[e.Path].Add(new ModeResult(ModeNames.BlockNewExecutables, false, "only the LockHold service manages Sysmon")));
        }
    }

    /// <summary>A folder entry protects itself; a file entry protects the folder it lives in.</summary>
    internal static string FolderOf(string path) =>
        Native.Attributes(path) is { } a && LockProbe.IsDirectory(a) ? path : Path.GetDirectoryName(path) ?? path;
}
