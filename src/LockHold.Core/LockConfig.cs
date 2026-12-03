using System.Text.Json;
using System.Text.Json.Serialization;

namespace LockHold;

internal enum ShareMode
{
    None,
    Read,
}

/// <summary>
/// One protected path and the protection modes chosen for it. <see cref="Hold"/> defaults to true so
/// configs from before 1.3 keep their behaviour.
/// </summary>
internal sealed record LockEntry(string Path, ShareMode Share)
{
    /// <summary>Keep the path open: no write, rename or delete, even for SYSTEM/admins.</summary>
    public bool Hold { get; init; } = true;

    /// <summary>Deny ACE for Everyone: no writing, deleting, attribute changes or taking ownership.</summary>
    public bool DenyAcl { get; init; }

    /// <summary>Keep an empty folder at this path, so no file of this name can exist here.</summary>
    public bool Placeholder { get; init; }

    /// <summary>Windows App Control (WDAC) deny rule: this file can never be loaded as a program or DLL.</summary>
    public bool BlockLoad { get; init; }

    /// <summary>Sysmon FileBlockExecutable: no new .exe/.dll/.sys may be created in this folder.</summary>
    public bool BlockNewExecutables { get; init; }

    /// <summary>With <see cref="DenyAcl"/> on a folder: the deny rule is inherited by everything inside.</summary>
    public bool DenyAclContents { get; init; }

    /// <summary>Hidden + System attributes (Explorer's default view hides it); original attributes restored.</summary>
    public bool Hide { get; init; }

    /// <summary>Defender Controlled Folder Access protects this folder (system-wide CFA is switched on).</summary>
    public bool ControlledFolder { get; init; }

    /// <summary>Report blocked attempts (App Control, Sysmon, refused permissions) as notifications.</summary>
    public bool Notify { get; init; }

    /// <summary>
    /// ProjFS vault (folders): contents live in a protected backing store and are projected only to
    /// <see cref="AllowedPrograms"/>; everyone else cannot write, delete or rename them, and (per the flags
    /// below) cannot see or open them.
    /// </summary>
    public bool Vault { get; init; }

    /// <summary>Vault: other programs see the names in the folder (but still cannot open them unless Accessible).</summary>
    public bool VaultVisible { get; init; }

    /// <summary>Vault: other programs may open/read the files (never write, delete or rename them).</summary>
    public bool VaultAccessible { get; init; }

    /// <summary>Vault: programs with full access, by file name (e.g. "explorer.exe") or full path.</summary>
    public IReadOnlyList<string> AllowedPrograms { get; init; } = [];

    /// <summary>Records compare lists by reference; compare their contents instead.</summary>
    public bool Equals(LockEntry? other) =>
        other is not null && Path == other.Path && Share == other.Share && Hold == other.Hold && DenyAcl == other.DenyAcl
        && Placeholder == other.Placeholder && BlockLoad == other.BlockLoad && BlockNewExecutables == other.BlockNewExecutables
        && DenyAclContents == other.DenyAclContents && Hide == other.Hide && ControlledFolder == other.ControlledFolder
        && Notify == other.Notify && Vault == other.Vault && VaultVisible == other.VaultVisible && VaultAccessible == other.VaultAccessible
        && AllowedPrograms.SequenceEqual(other.AllowedPrograms, StringComparer.OrdinalIgnoreCase);

    public override int GetHashCode() => HashCode.Combine(Path.ToUpperInvariant(), Share, Hold, Vault);
}

/// <summary>
/// Global options. BlockShutdown: object to shutdown/restart while at least one path is held.
/// NtfyUrl: optional ntfy topic URL (e.g. https://ntfy.example/lockhold) that alerts are POSTed to.
/// </summary>
internal sealed record LockSettings(bool BlockShutdown = false, string? NtfyUrl = null)
{
    internal static LockSettings Default { get; } = new();
}

internal sealed record LockConfig(IReadOnlyList<LockEntry> Entries)
{
    internal static LockConfig Empty { get; } = new([]);

    public LockSettings Settings { get; init; } = LockSettings.Default;

    /// <summary>
    /// Loads and sanitizes the config. A missing file is an empty config. A file without an
    /// "Entries" list is rejected with <see cref="InvalidDataException"/> so the caller keeps its
    /// current locks instead of releasing everything; individual bad entries are skipped and reported.
    /// </summary>
    internal static LockConfig Load(string file, Action<string>? warn = null)
    {
        if (!File.Exists(file))
        {
            return Empty;
        }

        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var raw = JsonSerializer.Deserialize(stream, ConfigJson.Default.RawConfig)
            ?? throw new InvalidDataException("config is null");
        if (raw.Entries is null)
        {
            throw new InvalidDataException("config has no \"Entries\" list");
        }

        var entries = Sanitize(raw.Entries, warn ?? (_ => { }));
        if (entries.Count == 0 && raw.Entries.Count > 0)
        {
            // Every entry was unusable: almost certainly a broken edit, not "release everything".
            throw new InvalidDataException("config lists entries but none of them is usable");
        }

        var ntfy = raw.Settings?.NtfyUrl is { } u && Uri.TryCreate(u, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http" ? u : null;
        return new LockConfig(entries) { Settings = new LockSettings(raw.Settings?.BlockShutdown ?? false, ntfy) };
    }

    private static List<LockEntry> Sanitize(IEnumerable<RawEntry?> entries, Action<string> warn)
    {
        var result = new List<LockEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in entries)
        {
            if (e?.Path is not { } path || string.IsNullOrWhiteSpace(path))
            {
                warn("config: skipped an entry without a path");
                continue;
            }

            if (!System.IO.Path.IsPathFullyQualified(path))
            {
                warn($"config: skipped non-absolute path '{path}'");
                continue;
            }

            var full = System.IO.Path.GetFullPath(path).TrimEnd('\\', '/');
            full = full.Length == 2 && full[1] == ':' ? full + "\\" : full;
            if (!seen.Add(full))
            {
                warn($"config: skipped duplicate '{path}'");
                continue;
            }

            result.Add(new LockEntry(full, e.Share ?? ShareMode.None)
            {
                Hold = e.Hold ?? true,
                DenyAcl = e.DenyAcl ?? false,
                Placeholder = e.Placeholder ?? false,
                BlockLoad = e.BlockLoad ?? false,
                BlockNewExecutables = e.BlockNewExecutables ?? false,
                DenyAclContents = e.DenyAclContents ?? false,
                Hide = e.Hide ?? false,
                ControlledFolder = e.ControlledFolder ?? false,
                Notify = e.Notify ?? false,
                Vault = e.Vault ?? false,
                VaultVisible = e.VaultVisible ?? false,
                VaultAccessible = e.VaultAccessible ?? false,
                AllowedPrograms = [.. (e.AllowedPrograms ?? []).Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim())],
            });
        }

        return result;
    }

    internal void Save(string file)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file) ?? ".");
        var tmp = $"{file}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
        var json = JsonSerializer.Serialize(this, ConfigJson.Default.LockConfig);
        using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        using (var writer = new StreamWriter(fs))
        {
            writer.Write(json);
            writer.Flush();
            fs.Flush(flushToDisk: true);
        }

        // The service may be reading the config right now (it reloads on every change); retry briefly.
        try
        {
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    File.Move(tmp, file, overwrite: true);
                    return;
                }
                catch (Exception ex) when (attempt < 20 && ex is IOException or UnauthorizedAccessException)
                {
                    Thread.Sleep(50);
                }
            }
        }
        finally
        {
            File.Delete(tmp);   // no-op after a successful move
        }
    }
}

internal sealed record RawEntry(string? Path, ShareMode? Share)
{
    public bool? Hold { get; init; }
    public bool? DenyAcl { get; init; }
    public bool? Placeholder { get; init; }
    public bool? BlockLoad { get; init; }
    public bool? BlockNewExecutables { get; init; }
    public bool? DenyAclContents { get; init; }
    public bool? Hide { get; init; }
    public bool? ControlledFolder { get; init; }
    public bool? Notify { get; init; }
    public bool? Vault { get; init; }
    public bool? VaultVisible { get; init; }
    public bool? VaultAccessible { get; init; }
    public IReadOnlyList<string>? AllowedPrograms { get; init; }
}

internal sealed record RawSettings(bool? BlockShutdown, string? NtfyUrl);

internal sealed record RawConfig(IReadOnlyList<RawEntry?>? Entries, RawSettings? Settings);

[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true, PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(LockConfig))]
[JsonSerializable(typeof(RawConfig))]
internal sealed partial class ConfigJson : JsonSerializerContext;
