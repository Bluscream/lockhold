using Microsoft.Win32.SafeHandles;

namespace LockHold;

/// <summary>Holds handles for the configured entries; <see cref="Reconcile"/> converges to a config.</summary>
internal sealed class LockEngine(Action<string> log) : IDisposable
{
    private readonly Dictionary<string, (ShareMode Share, SafeFileHandle Handle)> held = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock gate = new();

    internal int HeldCount
    {
        get { lock (gate) { return held.Count; } }
    }

    internal void Reconcile(LockConfig config)
    {
        lock (gate)
        {
            var wanted = config.Entries
                .GroupBy(e => e.Path, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Last().Share, StringComparer.OrdinalIgnoreCase);
            foreach (var path in held.Keys.ToList())
            {
                if (!wanted.TryGetValue(path, out var share) || share != held[path].Share)
                {
                    Release(path);
                }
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
        if (!Directory.Exists(path) && !File.Exists(path))
        {
            return;
        }

        var handle = LockProbe.Hold(path, share, out var error);
        if (handle.IsInvalid)
        {
            handle.Dispose();
            log($"failed  {path} (Win32 error {error}), will retry");
            return;
        }

        held[path] = (share, handle);
        log($"locked  {path} (share {share})");
    }

    private void Release(string path)
    {
        held[path].Handle.Dispose();
        _ = held.Remove(path);
        log($"released {path}");
    }

    public void Dispose()
    {
        lock (gate)
        {
            foreach (var path in held.Keys.ToList())
            {
                Release(path);
            }
        }
    }
}
