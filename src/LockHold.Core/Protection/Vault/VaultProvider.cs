using Microsoft.Windows.ProjFS;

namespace LockHold;

/// <summary>
/// The ProjFS provider for one vault: projects the backing store into the root, but only to processes the
/// rules allow; refuses writes/deletes/renames/hardlinks by everyone else; mirrors changes made by allowed
/// programs into the backing store; and removes on-disk copies after use (<see cref="VaultCleaner"/>), so
/// files are hidden and unreadable again. Verified: opening cannot be refused by ProjFS (post-notification),
/// so reading is controlled via data delivery and by removing hydrated copies after every close.
/// </summary>
internal sealed class VaultProvider : IRequiredCallbacks, IDisposable
{
    private readonly VirtualizationInstance instance;
    private readonly string backing;
    private readonly VaultRules rules;
    private readonly Action<string> log;
    private readonly VaultCleaner cleaner;
    private readonly Dictionary<Guid, (bool Done, List<FileSystemInfo> Items)> enumerations = [];

    internal VaultProvider(string root, string backing, Guid instanceId, VaultRules rules, Action<string> log)
    {
        this.backing = backing;
        this.rules = rules;
        this.log = log;
        _ = instanceId;   // the root was marked with this id; ProjFS reads it from the root itself
        // FileOpened must be part of the mask: ProjFS fixes a handle's notifications when it is opened.
        const NotificationType mask = NotificationType.FileOpened | NotificationType.PreDelete | NotificationType.PreRename | NotificationType.PreCreateHardlink
            | NotificationType.FilePreConvertToFull | NotificationType.NewFileCreated | NotificationType.FileOverwritten
            | NotificationType.FileRenamed | NotificationType.FileHandleClosedNoModification
            | NotificationType.FileHandleClosedFileModified | NotificationType.FileHandleClosedFileDeleted;
        instance = new VirtualizationInstance(root, 0, 0, false, [new NotificationMapping(mask, string.Empty)]);
        cleaner = new VaultCleaner(root, backing, instance, log);
        WireNotifications();
    }

    internal HResult Start() => instance.StartVirtualizing(this);

    private void WireNotifications()
    {
        instance.OnNotifyFileOpened = (string rel, bool dir, uint pid, string img, out NotificationType mask) =>
        {
            mask = NotificationType.UseExistingMask;
            return true;   // opening cannot be refused effectively (post-notification); reading is controlled via data delivery
        };
        instance.OnNotifyPreDelete = (rel, dir, pid, img) => Guard("delete", rel, img);
        instance.OnNotifyPreRename = (rel, dest, pid, img) => Guard("rename", rel, img);
        instance.OnNotifyPreCreateHardlink = (rel, dest, pid, img) => Guard("hardlink", rel, img);
        instance.OnNotifyFilePreConvertToFull = (rel, pid, img) => Guard("write", rel, img);
        instance.OnNotifyNewFileCreated = (string rel, bool dir, uint pid, string img, out NotificationType mask) =>
        {
            mask = NotificationType.UseExistingMask;
            if (dir && rules.IsAllowed(img))
            {
                _ = Directory.CreateDirectory(Path.Combine(backing, rel));
            }
        };
        instance.OnNotifyFileOverwritten = (string rel, bool dir, uint pid, string img, out NotificationType mask) =>
        {
            mask = NotificationType.UseExistingMask;
            if (!rules.MayChange(img))
            {
                log($"vault: {Path.GetFileName(img)} overwrote {rel}; it is reverted once the file is closed");
            }
        };
        instance.OnNotifyFileRenamed = (string rel, string dest, bool dir, uint pid, string img, out NotificationType mask) =>
        {
            mask = NotificationType.UseExistingMask;
            cleaner.MirrorRename(rel, dest, rules.IsAllowed(img));
        };
        instance.OnNotifyFileHandleClosedNoModification = (rel, dir, pid, img) => cleaner.Schedule(rel, dir, keepChanges: false);
        instance.OnNotifyFileHandleClosedFileModifiedOrDeleted = (rel, dir, modified, deleted, pid, img) =>
        {
            if (deleted)
            {
                cleaner.MirrorDelete(rel, rules.IsAllowed(img));
            }
            else
            {
                cleaner.Schedule(rel, dir, keepChanges: modified && rules.IsAllowed(img));
            }
        };
    }

    private bool Guard(string what, string rel, string image)
    {
        var ok = rules.MayChange(image);
        if (!ok)
        {
            log($"vault: refused {what} of {rel} by {Path.GetFileName(image)}");
        }

        return ok;
    }

    public HResult StartDirectoryEnumerationCallback(int commandId, Guid enumerationId, string relativePath, uint pid, string image)
    {
        var dir = new DirectoryInfo(Path.Combine(backing, relativePath));
        var items = rules.MaySee(image) && dir.Exists
            ? dir.EnumerateFileSystemInfos().OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ToList()
            : [];
        lock (enumerations)
        {
            enumerations[enumerationId] = (false, items);
        }

        return HResult.Ok;
    }

    public HResult GetDirectoryEnumerationCallback(int commandId, Guid enumerationId, string filterFileName, bool restartScan,
        IDirectoryEnumerationResults result)
    {
        lock (enumerations)
        {
            if (!enumerations.TryGetValue(enumerationId, out var e))
            {
                return HResult.InternalError;
            }

            if (!e.Done || restartScan)
            {
                foreach (var i in e.Items.Where(i => string.IsNullOrEmpty(filterFileName) || Utils.IsFileNameMatch(i.Name, filterFileName)))
                {
                    _ = result.Add(i.Name, i is FileInfo f ? f.Length : 0, i is DirectoryInfo, i.Attributes,
                        i.CreationTime, i.LastAccessTime, i.LastWriteTime, i.LastWriteTime);
                }
            }

            enumerations[enumerationId] = (true, e.Items);
        }

        return HResult.Ok;
    }

    public HResult EndDirectoryEnumerationCallback(Guid enumerationId)
    {
        lock (enumerations)
        {
            _ = enumerations.Remove(enumerationId);
        }

        return HResult.Ok;
    }

    public HResult GetPlaceholderInfoCallback(int commandId, string relativePath, uint pid, string image)
    {
        var full = Path.Combine(backing, relativePath);
        FileSystemInfo? info = File.Exists(full) ? new FileInfo(full) : Directory.Exists(full) ? new DirectoryInfo(full) : null;
        if (info is null || !rules.MaySee(image))
        {
            return HResult.FileNotFound;   // hidden: even a known name does not exist for this process
        }

        return instance.WritePlaceholderInfo(relativePath, info.CreationTime, info.LastAccessTime, info.LastWriteTime,
            info.LastWriteTime, info.Attributes, info is FileInfo f ? f.Length : 0, info is DirectoryInfo, new byte[128], new byte[128]);
    }

    public HResult GetFileDataCallback(int commandId, string relativePath, ulong byteOffset, uint length, Guid dataStreamId,
        byte[] contentId, byte[] providerId, uint pid, string image)
    {
        if (!rules.MayRead(image))
        {
            log($"vault: refused reading {relativePath} by {Path.GetFileName(image)}");
            return HResult.AccessDenied;
        }

        try
        {
            using var fs = new FileStream(Path.Combine(backing, relativePath), FileMode.Open, FileAccess.Read, FileShare.Read);
            fs.Position = (long)byteOffset;
            using var buffer = instance.CreateWriteBuffer(length);
            var chunk = new byte[Math.Min(length, 1024 * 1024)];
            ulong written = 0;
            while (written < length)
            {
                var read = fs.Read(chunk, 0, (int)Math.Min((ulong)chunk.Length, length - written));
                if (read == 0)
                {
                    break;
                }

                buffer.Stream.Write(chunk, 0, read);
                written += (ulong)read;
            }

            return instance.WriteFileData(dataStreamId, buffer, byteOffset, (uint)written);
        }
        catch (IOException ex)
        {
            log($"vault: reading {relativePath} from the backing store failed: {ex.Message}");
            return HResult.InternalError;
        }
    }

    public void Dispose()
    {
        instance.StopVirtualizing();
        cleaner.Dispose();
        instance.Dispose();
    }
}
