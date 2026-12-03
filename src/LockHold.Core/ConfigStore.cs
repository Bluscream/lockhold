namespace LockHold;

/// <summary>
/// Read-modify-write access to config.json for the UI. Every mutation reloads the file first, so
/// edits made elsewhere (another UI, a script, the owner by hand) are never overwritten with a stale
/// copy, and an unreadable/invalid file is never replaced: the mutation throws instead.
/// </summary>
internal sealed class ConfigStore(string file)
{
    internal string File { get; } = file;

    internal LockConfig Load(Action<string>? warn = null) => LockConfig.Load(File, warn);

    /// <summary>Adds paths that are not configured yet; returns the ones actually added.</summary>
    internal IReadOnlyList<LockEntry> Add(IEnumerable<string> paths, ShareMode share)
    {
        var added = new List<LockEntry>();
        Mutate(entries =>
        {
            var known = entries.Select(e => e.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var p in paths)
            {
                var full = Normalize(p);
                if (known.Add(full))
                {
                    var entry = new LockEntry(full, share);
                    entries.Add(entry);
                    added.Add(entry);
                }
            }
        });
        return added;
    }

    /// <summary>Re-adds previously removed entries (undo), keeping their share mode.</summary>
    internal void Restore(IEnumerable<LockEntry> removed) => Mutate(entries =>
    {
        var known = entries.Select(e => e.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        entries.AddRange(removed.Where(r => known.Add(r.Path)));
    });

    /// <summary>Removes the given paths; returns the removed entries for undo.</summary>
    internal IReadOnlyList<LockEntry> Remove(IReadOnlySet<string> paths)
    {
        var removed = new List<LockEntry>();
        Mutate(entries =>
        {
            removed.AddRange(entries.Where(e => paths.Contains(e.Path)));
            _ = entries.RemoveAll(e => paths.Contains(e.Path));
        });
        return removed;
    }

    /// <summary>Replaces <paramref name="oldPath"/> with <paramref name="updated"/> (edit dialog).</summary>
    internal void Update(string oldPath, LockEntry updated) => Mutate(entries =>
    {
        var normalized = updated with { Path = Normalize(updated.Path) };
        var i = entries.FindIndex(e => string.Equals(e.Path, oldPath, StringComparison.OrdinalIgnoreCase));
        _ = entries.RemoveAll(e => string.Equals(e.Path, oldPath, StringComparison.OrdinalIgnoreCase)
                                   || string.Equals(e.Path, normalized.Path, StringComparison.OrdinalIgnoreCase));
        if (i < 0 || i > entries.Count)
        {
            entries.Add(normalized);
        }
        else
        {
            entries.Insert(i, normalized);
        }
    });

    internal static string Normalize(string path)
    {
        var trimmed = path.Trim().Trim('"');
        if (!Path.IsPathFullyQualified(trimmed))
        {
            throw new ArgumentException($"not an absolute path: {path}", nameof(path));
        }

        var full = Path.GetFullPath(trimmed).TrimEnd('\\', '/');
        return full.Length == 2 && full[1] == ':' ? full + "\\" : full;
    }

    /// <summary>Replaces the global settings, keeping all entries.</summary>
    internal void SetSettings(LockSettings settings)
    {
        var current = Load();
        (current with { Settings = settings }).Save(File);
    }

    private void Mutate(Action<List<LockEntry>> change)
    {
        var current = Load();
        var entries = current.Entries.ToList();
        change(entries);
        (current with { Entries = entries }).Save(File);   // settings are carried over unchanged
    }
}
