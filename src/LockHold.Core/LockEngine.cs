using Microsoft.Win32.SafeHandles;

namespace LockHold;

/// <summary>Holds handles for the configured entries; <see cref="Reconcile"/> converges to a config.</summary>
/// <remarks>Logs only state changes, so a path that keeps failing does not flood the log every retry.</remarks>
internal sealed class LockEngine(Action<string> log) : IDisposable
{
    private readonly Dictionary<string, (ShareMode Share, SafeFileHandle Handle)> held = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, EntryStatus> status = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock gate = new();
    private bool disposed;

    internal int HeldCount
    {
        get { lock (gate) { return held.Count; } }
    }

    internal IReadOnlyList<EntryStatus> Snapshot()
    {
        lock (gate)
        {
            return [.. status.Values.OrderBy(s => s.Path, StringComparer.OrdinalIgnoreCase)];
        }
    }

    internal void Reconcile(LockConfig config)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            var wanted = config.Entries.ToDictionary(e => e.Path, e => e.Share, StringComparer.OrdinalIgnoreCase);
            foreach (var path in held.Keys.ToList())
            {
                // Released when removed, when its share mode changed, or when the path vanished (dismounted volume).
                if (!wanted.TryGetValue(path, out var share) || share != held[path].Share || Native.Attributes(path) is null)
                {
                    Release(path, wanted.ContainsKey(path) ? null : "released");
                }
            }

            foreach (var path in status.Keys.Where(p => !wanted.ContainsKey(p)).ToList())
            {
                _ = status.Remove(path);
            }

            foreach (var (path, share) in wanted)
            {
                if (!held.ContainsKey(path))
                {
                    TryHold(path, share);
                }
            }
        }
    }

    private void TryHold(string path, ShareMode share)
    {
        if (Native.Attributes(path) is not { } attributes)
        {
            SetStatus(path, HoldStatus.Missing, 0, false, $"waiting {path} (does not exist yet)");
            return;
        }

        var handle = LockProbe.Hold(path, share, out var error);
        if (handle.IsInvalid)
        {
            handle.Dispose();
            SetStatus(path, HoldStatus.Failed, error, LockProbe.IsDirectory(attributes), $"failed  {path} (Win32 error {error}), will retry");
            return;
        }

        held[path] = (share, handle);
        SetStatus(path, HoldStatus.Held, 0, LockProbe.IsDirectory(attributes), $"locked  {path} (share {share})");
    }

    private void SetStatus(string path, HoldStatus newStatus, int error, bool isDirectory, string message)
    {
        if (status.TryGetValue(path, out var old) && old.Status == newStatus && old.Error == error)
        {
            return;
        }

        status[path] = new EntryStatus(path, newStatus, error, DateTime.Now, isDirectory);
        log(message);
    }

    private void Release(string path, string? reason)
    {
        held[path].Handle.Dispose();
        _ = held.Remove(path);
        if (reason is not null)
        {
            log($"{reason} {path}");
        }
        else
        {
            _ = status.Remove(path);   // re-evaluated right away by the caller
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            foreach (var path in held.Keys.ToList())
            {
                Release(path, "released");
            }

            status.Clear();
        }
    }
}
