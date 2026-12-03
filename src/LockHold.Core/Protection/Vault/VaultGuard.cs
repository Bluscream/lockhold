using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Windows.ProjFS;

namespace LockHold;

/// <summary>Persisted per vault: the ProjFS instance id the root was marked with, and its backing store.</summary>
internal sealed record VaultState(Guid InstanceId, string Backing);

/// <summary>
/// Lifecycle of "Vault (ProjFS)" folders. Enabling moves the folder's contents into a backing store under
/// the data dir and turns the folder into a ProjFS root served by <see cref="VaultProvider"/>. Disabling
/// stops the provider, saves any copies changed by allowed programs, rebuilds the folder and moves the
/// contents back. Started vaults are resumed after a service restart without moving data again.
/// </summary>
internal sealed class VaultGuard(string dataDir, Action<string> log) : IDisposable
{
    private readonly string stateFile = Path.Combine(dataDir, "vaults.json");
    private readonly Dictionary<string, (VaultProvider Provider, string RulesKey)> running = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, VaultState>? states;

    internal ModeResult Apply(LockEntry entry)
    {
        LoadStates();
        var key = $"{entry.VaultVisible}|{entry.VaultAccessible}|{string.Join(';', entry.AllowedPrograms)}";
        if (running.TryGetValue(entry.Path, out var r))
        {
            if (r.RulesKey == key)
            {
                return Ok(entry);
            }

            r.Provider.Dispose();   // rules changed: restart the provider, no data moves
            _ = running.Remove(entry.Path);
        }

        try
        {
            var state = Enable(entry.Path);
            var rules = new VaultRules(entry.VaultVisible, entry.VaultAccessible, entry.AllowedPrograms);
            var provider = new VaultProvider(entry.Path, state.Backing, state.InstanceId, rules, log);
            var hr = provider.Start();
            if (hr != HResult.Ok)
            {
                provider.Dispose();
                return new ModeResult(ModeNames.Vault, false, $"ProjFS did not start ({hr}); is the \"Windows Projected File System\" feature on?");
            }

            running[entry.Path] = (provider, key);
            return Ok(entry);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DllNotFoundException or InvalidOperationException)
        {
            return new ModeResult(ModeNames.Vault, false, ex is DllNotFoundException
                ? "ProjFS is not installed: enable the Windows feature \"Windows Projected File System\""
                : ex.Message);
        }
    }

    /// <summary>Restores every vault not in <paramref name="keep"/>.</summary>
    internal void RestoreAllExcept(IReadOnlySet<string> keep)
    {
        LoadStates();
        foreach (var root in states!.Keys.Where(k => !keep.Contains(k)).ToList())
        {
            Restore(root);
        }
    }

    private static ModeResult Ok(LockEntry e) => new(ModeNames.Vault, true,
        $"{(e.VaultVisible ? "names visible" : "hidden")}, {(e.VaultAccessible ? "readable" : "unreadable")} for others; " +
        $"full access: {(e.AllowedPrograms.Count == 0 ? "nobody" : string.Join(", ", e.AllowedPrograms))}");

    private VaultState Enable(string root)
    {
        if (states!.TryGetValue(root, out var existing))
        {
            return existing;   // already converted (service restart): just serve it again
        }

        var backing = Path.Combine(dataDir, "vaults", Hash(root));
        _ = Directory.CreateDirectory(backing);
        _ = Directory.CreateDirectory(root);
        MoveContents(root, backing);
        var state = new VaultState(Guid.NewGuid(), backing);
        states[root] = state;
        SaveStates();   // before marking: a crash now leaves data in the backing store, never lost
        var hr = VirtualizationInstance.MarkDirectoryAsVirtualizationRoot(root, state.InstanceId);
        if (hr != HResult.Ok)
        {
            throw new InvalidOperationException($"could not make {root} a ProjFS root ({hr})");
        }

        log($"vault: {root} converted, contents in {backing}");
        return state;
    }

    private void Restore(string root)
    {
        if (running.Remove(root, out var r))
        {
            r.Provider.Dispose();
        }

        var state = states![root];
        try
        {
            if (Directory.Exists(root))
            {
                SaveChangedCopies(root, root, state.Backing);
                Directory.Delete(root, recursive: true);   // only placeholders/tombstones and saved copies remain
            }

            _ = Directory.CreateDirectory(root);
            MoveContents(state.Backing, root);
            Directory.Delete(state.Backing, recursive: true);
            _ = states.Remove(root);
            SaveStates();
            log($"vault: {root} restored to a normal folder");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log($"vault: restoring {root} failed, data stays in {state.Backing}; will retry: {ex.Message}");
        }
    }

    /// <summary>Copies files that exist as full (changed) copies in the root back into the backing store.</summary>
    private static void SaveChangedCopies(string root, string dir, string backing)
    {
        foreach (var file in Directory.EnumerateFiles(dir))
        {
            if (Utils.TryGetOnDiskFileState(file, out var s) && s.HasFlag(OnDiskFileState.Full))
            {
                var target = Path.Combine(backing, Path.GetRelativePath(root, file));
                _ = Directory.CreateDirectory(Path.GetDirectoryName(target) ?? backing);
                File.Copy(file, target, overwrite: true);
            }
        }

        foreach (var sub in Directory.EnumerateDirectories(dir))
        {
            SaveChangedCopies(root, sub, backing);
        }
    }

    /// <summary>Moves everything inside <paramref name="from"/> into <paramref name="to"/>, across volumes if needed.</summary>
    internal static void MoveContents(string from, string to)
    {
        foreach (var entry in new DirectoryInfo(from).EnumerateFileSystemInfos())
        {
            var target = Path.Combine(to, entry.Name);
            try
            {
                if (entry is DirectoryInfo d)
                {
                    d.MoveTo(target);
                }
                else
                {
                    File.Move(entry.FullName, target, overwrite: true);
                }
            }
            catch (IOException) when (entry is DirectoryInfo d2)
            {
                // different volume: copy, then delete the source only after the copy succeeded
                _ = Directory.CreateDirectory(target);
                MoveContents(d2.FullName, target);
                d2.Delete();
            }
        }
    }

    private static string Hash(string path) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(path.ToUpperInvariant())))[..16];

    private void LoadStates()
    {
        if (states is not null)
        {
            return;
        }

        try
        {
            states = File.Exists(stateFile)
                ? new Dictionary<string, VaultState>(JsonSerializer.Deserialize(File.ReadAllText(stateFile), ProtectionJson.Default.DictionaryStringVaultState) ?? [],
                    StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, VaultState>(StringComparer.OrdinalIgnoreCase);
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException($"vaults.json is unreadable; refusing to touch vaults: {ex.Message}", ex);
        }
    }

    private void SaveStates() => File.WriteAllText(stateFile, JsonSerializer.Serialize(states, ProtectionJson.Default.DictionaryStringVaultState));

    /// <summary>Stops serving (the folders then look empty to everyone) but keeps them converted.</summary>
    public void Dispose()
    {
        foreach (var (provider, _) in running.Values)
        {
            provider.Dispose();
        }

        running.Clear();
    }
}
