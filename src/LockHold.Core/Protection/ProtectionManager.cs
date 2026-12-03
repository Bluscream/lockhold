namespace LockHold;

/// <summary>
/// Applies every non-handle protection mode. Per path, before the handle is taken: placeholder, hide,
/// deny ACL (in that order: the deny rule blocks attribute changes, even for SYSTEM). System-wide,
/// collected over all entries: App Control policy, Sysmon rules, Controlled Folder Access, audit rules
/// and the alert watcher. Everything an entry no longer wants is undone exactly; a placeholder folder is
/// left in place since it is empty and harmless.
/// </summary>
internal sealed class ProtectionManager : IDisposable
{
    private readonly AclGuard acl;
    private readonly HideGuard hide;
    private readonly VaultGuard vault;
    private readonly WdacPolicy? wdac;
    private readonly SysmonRules? sysmon;
    private readonly CfaGuard? cfa;
    private readonly AuditGuard? audit;
    private readonly AlertWatcher? alerts;
    private readonly Dictionary<string, List<ModeResult>> results = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="systemWide">False for tests and --console runs: never touch machine-wide settings.</param>
    internal ProtectionManager(string dataDir, Action<string> log, bool systemWide)
    {
        acl = new AclGuard(Path.Combine(dataDir, "acl-backup.json"), log);
        hide = new HideGuard(Path.Combine(dataDir, "hide-backup.json"), log);
        vault = new VaultGuard(dataDir, log);   // per folder, not machine-wide: also active in tests
        if (systemWide)
        {
            wdac = new WdacPolicy(dataDir, log);
            sysmon = new SysmonRules(dataDir, log);
            cfa = new CfaGuard(dataDir, log);
            audit = new AuditGuard(dataDir, log);
            alerts = new AlertWatcher(dataDir, log);
        }
    }

    internal IReadOnlyList<ModeResult> ResultsFor(string path) =>
        results.TryGetValue(path, out var r) ? r : [];

    /// <summary>Before the handles are reconciled: placeholders, attributes and ACLs.</summary>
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

            if (e.Hide)
            {
                list.Add(WithoutDenyRule(e.Path, () => hide.Apply(e.Path)));
            }

            if (e.DenyAcl)
            {
                list.Add(acl.Apply(e.Path, e.DenyAclContents));
            }

            if (e.Vault)
            {
                list.Add(vault.Apply(e));
            }
        }

        vault.RestoreAllExcept(Paths(config, e => e.Vault));

        var keepHidden = Paths(config, e => e.Hide);
        foreach (var path in hide.HiddenPaths.Where(p => !keepHidden.Contains(p)).ToList())
        {
            _ = WithoutDenyRule(path, () => hide.Restore(path) ? null : new ModeResult(ModeNames.Hide, false, "restore failed"));
        }

        var keepAcl = Paths(config, e => e.DenyAcl);
        foreach (var path in acl.ProtectedPaths.Where(p => !keepAcl.Contains(p)).ToList())
        {
            acl.Restore(path);
        }
    }

    /// <summary>After the handles: the system-wide mechanisms (each only acts when its path set changed).</summary>
    internal void ApplySystemWide(LockConfig config)
    {
        // A placeholder is a folder named like the file: block that exact name. A real folder: everything in it.
        Attach(config, e => e.BlockLoad, ModeNames.BlockLoad, wdac is null ? null : paths => wdac.Apply(paths),
            e => !e.Placeholder && IsDirectory(e.Path) ? e.Path.TrimEnd('\\') + @"\*" : e.Path);
        Attach(config, e => e.BlockNewExecutables, ModeNames.BlockNewExecutables, sysmon is null ? null : paths => sysmon.Apply(paths), e => FolderOf(e.Path));
        Attach(config, e => e.ControlledFolder, ModeNames.ControlledFolder, cfa is null ? null : paths => cfa.Apply(paths), e => FolderOf(e.Path));
        Attach(config, e => e.Notify, ModeNames.Notify, audit is null ? null : paths => audit.Apply(paths), e => e.Path);
        alerts?.Update([.. config.Entries.Where(e => e.Notify).Select(e => e.Path)], config.Settings.NtfyUrl);
    }

    /// <summary>
    /// Runs one system-wide mechanism over the distinct targets of the entries that want it, and attaches
    /// its result to each of those entries. Outside the real service the mechanism is null.
    /// </summary>
    private void Attach(LockConfig config, Func<LockEntry, bool> wants, string mode,
        Func<IReadOnlyCollection<string>, ModeResult>? apply, Func<LockEntry, string> target)
    {
        var entries = config.Entries.Where(wants).ToList();
        var targets = entries.Select(target).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var result = apply is null
            ? new ModeResult(mode, false, "only the LockHold service applies this")
            : apply(targets);
        if (entries.Count > 0)
        {
            entries.ForEach(e => results[e.Path].Add(result));
        }
    }

    /// <summary>The deny rule blocks attribute changes; lift it briefly when hide has to change attributes.</summary>
    private ModeResult WithoutDenyRule(string path, Func<ModeResult?> action)
    {
        var guarded = acl.IsGuarded(path);
        var result = action();
        if (result is { Ok: false } && guarded)
        {
            acl.Restore(path);
            result = action();   // the deny rule is re-added right after, in ApplyPerPath
        }

        return result ?? new ModeResult(ModeNames.Hide, true, "restored");
    }

    private static HashSet<string> Paths(LockConfig config, Func<LockEntry, bool> wants) =>
        config.Entries.Where(wants).Select(e => e.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static bool IsDirectory(string path) => Native.Attributes(path) is { } a && LockProbe.IsDirectory(a);

    /// <summary>A folder entry protects itself; a file entry protects the folder it lives in.</summary>
    internal static string FolderOf(string path) => IsDirectory(path) ? path : Path.GetDirectoryName(path) ?? path;

    public void Dispose()
    {
        alerts?.Dispose();
        vault.Dispose();
    }
}
