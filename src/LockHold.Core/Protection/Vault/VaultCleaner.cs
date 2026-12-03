using Microsoft.Windows.ProjFS;

namespace LockHold;

/// <summary>
/// Keeps a vault's root free of on-disk copies, without ever losing data (prototype lesson: deleting a
/// copy while someone writes to it lost the write). A copy is removed only after it has been closed for
/// a second, while nobody has it open (exclusive open), and - if an allowed program changed it - only
/// after it was copied back to the backing store and verified unchanged since. Changes by programs that
/// are not allowed are never copied back; their copy is removed, which reverts the file.
/// </summary>
internal sealed class VaultCleaner(string root, string backing, VirtualizationInstance instance, Action<string> log) : IDisposable
{
    private static readonly TimeSpan Quiet = TimeSpan.FromSeconds(1);
    private const UpdateType Force = UpdateType.AllowDirtyMetadata | UpdateType.AllowDirtyData | UpdateType.AllowReadOnly | UpdateType.AllowTombstone;
    private readonly Dictionary<string, (DateTime LastClose, bool KeepChanges)> pending = new(StringComparer.OrdinalIgnoreCase);
    private readonly CancellationTokenSource stop = new();

    internal void Schedule(string rel, bool isDirectory, bool keepChanges)
    {
        if (isDirectory || rel.Length == 0)
        {
            return;
        }

        bool start;
        lock (pending)
        {
            start = !pending.ContainsKey(rel);
            var keep = keepChanges || (pending.TryGetValue(rel, out var p) && p.KeepChanges);
            pending[rel] = (DateTime.Now, keep);
        }

        if (start)
        {
            _ = Task.Run(() => CleanWhenQuietAsync(rel, stop.Token));
        }
    }

    internal void MirrorDelete(string rel, bool allowed)
    {
        if (!allowed)
        {
            return;   // only possible for files that were never projected (created by others); nothing to mirror
        }

        var target = Path.Combine(backing, rel);
        if (File.Exists(target))
        {
            File.Delete(target);
        }
        else if (Directory.Exists(target))
        {
            Directory.Delete(target, recursive: true);
        }

        log($"vault: {rel} deleted by an allowed program");
    }

    internal void MirrorRename(string rel, string dest, bool allowed)
    {
        var from = Path.Combine(backing, rel);
        if (!allowed || !(File.Exists(from) || Directory.Exists(from)))
        {
            return;
        }

        var to = Path.Combine(backing, dest);
        _ = Directory.CreateDirectory(Path.GetDirectoryName(to) ?? backing);
        if (File.Exists(from))
        {
            File.Move(from, to, overwrite: true);
        }
        else
        {
            Directory.Move(from, to);
        }

        log($"vault: {rel} renamed to {dest} by an allowed program");
        Schedule(dest, Directory.Exists(to), keepChanges: false);
    }

    private async Task CleanWhenQuietAsync(string rel, CancellationToken token)
    {
        for (var attempt = 0; attempt < 600 && !token.IsCancellationRequested; attempt++)
        {
            await Task.Delay(Quiet, token).ConfigureAwait(false);
            bool keep;
            lock (pending)
            {
                if (!pending.TryGetValue(rel, out var p))
                {
                    return;
                }

                if (DateTime.Now - p.LastClose < Quiet)
                {
                    continue;   // closed again recently
                }

                keep = p.KeepChanges;
            }

            if (TryClean(rel, keep))
            {
                lock (pending)
                {
                    _ = pending.Remove(rel);
                }

                return;
            }
        }

        log($"vault: {rel} stayed on disk (in use for a long time); retried on its next close");
    }

    /// <summary>True when the copy is gone; false to try again later.</summary>
    private bool TryClean(string rel, bool keepChanges)
    {
        var onDisk = Path.Combine(root, rel);
        if (!File.Exists(onDisk))
        {
            return true;
        }

        try
        {
            FileInfo before;
            using (var exclusive = new FileStream(onDisk, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                before = new FileInfo(onDisk);
                // Only an allowed program's changes go into the backing store. A copy changed by anyone else
                // (e.g. overwritten, which ProjFS cannot refuse beforehand) is discarded: the original returns.
                if (keepChanges)
                {
                    var target = Path.Combine(backing, rel);
                    _ = Directory.CreateDirectory(Path.GetDirectoryName(target) ?? backing);
                    using var copy = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None);
                    exclusive.CopyTo(copy);
                    log($"vault: saved {rel} ({before.Length} bytes) to the backing store");
                }
            }

            var after = new FileInfo(onDisk);
            if (after.Length != before.Length || after.LastWriteTimeUtc != before.LastWriteTimeUtc)
            {
                return false;   // changed between copy and removal: copy again first
            }

            var hr = instance.DeleteFile(rel, Force, out var cause);
            if (hr != HResult.Ok && hr != HResult.FileNotFound)
            {
                log($"vault: could not remove the copy of {rel}: {hr} {cause}");
                return false;
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;   // still open somewhere
        }
    }

    public void Dispose()
    {
        stop.Cancel();
        stop.Dispose();
    }
}
