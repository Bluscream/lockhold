using System.Security.AccessControl;
using System.Security.Principal;
using Xunit;

namespace LockHold.Tests;

/// <summary>Per-path modes (placeholder, deny ACL) and the config/state plumbing for all modes.</summary>
public sealed class ProtectionModeTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("lockhold-modes-").FullName;
    private readonly List<string> log = [];

    [Fact]
    public void OldConfigsKeepHoldingAndNewFlagsRoundTrip()
    {
        var file = Path.Combine(root, "config.json");
        File.WriteAllText(file, """{"Entries":[{"Path":"C:\\a.dll"},{"Path":"C:\\b","Hold":false,"DenyAcl":true,"Placeholder":true,"BlockLoad":true,"BlockNewExecutables":true}]}""");

        var config = LockConfig.Load(file);
        Assert.True(config.Entries[0].Hold);
        Assert.False(config.Entries[0].DenyAcl);
        var b = config.Entries[1];
        Assert.True(!b.Hold && b.DenyAcl && b.Placeholder && b.BlockLoad && b.BlockNewExecutables);

        config.Save(file);
        Assert.Equal(b, LockConfig.Load(file).Entries[1]);
    }

    [Fact]
    public void PlaceholderCreatesAFolderAndRefusesAnExistingFile()
    {
        var path = Path.Combine(root, "stub.dll");
        Assert.True(Placeholder.Ensure(path).Ok);
        Assert.True(Directory.Exists(path));

        var file = Path.Combine(root, "real.dll");
        File.WriteAllText(file, "x");
        var r = Placeholder.Ensure(file);
        Assert.False(r.Ok);
        Assert.True(File.Exists(file));   // never touched
    }

    [Fact]
    public void DenyAclBlocksWritingAndIsRestoredExactly()
    {
        var file = Path.Combine(root, "guarded.bin");
        File.WriteAllText(file, "x");
        var before = new FileInfo(file).GetAccessControl(AccessControlSections.Access).GetSecurityDescriptorSddlForm(AccessControlSections.Access);
        var guard = new AclGuard(Path.Combine(root, "acl.json"), log.Add);

        Assert.True(guard.Apply(file).Ok);
        _ = Assert.Throws<UnauthorizedAccessException>(() => File.WriteAllText(file, "changed"));
        _ = Assert.Throws<UnauthorizedAccessException>(() => File.SetAttributes(file, FileAttributes.Hidden));
        // Deleting is NOT covered: full control on the parent folder grants "delete child", which a deny
        // on the file itself cannot override. Only "In use" blocks that (documented in the UI text).
        Assert.True(guard.Apply(file).Ok);   // idempotent

        // A new guard instance must find the backup on disk (service restart).
        new AclGuard(Path.Combine(root, "acl.json"), log.Add).Restore(file);
        var after = new FileInfo(file).GetAccessControl(AccessControlSections.Access).GetSecurityDescriptorSddlForm(AccessControlSections.Access);
        Assert.Equal(before, after);
        File.WriteAllText(file, "writable again");
    }

    [Fact]
    public void DenyAclOnAFolderBlocksNewFilesInside()
    {
        var dir = Directory.CreateDirectory(Path.Combine(root, "nofiles")).FullName;
        var guard = new AclGuard(Path.Combine(root, "acl.json"), log.Add);
        Assert.True(guard.Apply(dir).Ok);

        _ = Assert.Throws<UnauthorizedAccessException>(() => File.WriteAllText(Path.Combine(dir, "new.dll"), "x"));
        guard.Restore(dir);
        File.WriteAllText(Path.Combine(dir, "new.dll"), "x");
    }

    [Fact]
    public void ServiceAppliesModesWithoutHoldingAndReportsThem()
    {
        var stub = Path.Combine(root, "sdk.dll");
        var cfg = Path.Combine(root, "config.json");
        new LockConfig([new LockEntry(stub, ShareMode.None) { Hold = false, Placeholder = true, DenyAcl = true, BlockLoad = true }]).Save(cfg);

        using (var host = new ServiceHost(cfg, new FileLog(Path.Combine(root, "log.txt"))))
        {
            host.Start();
            var s = ServiceState.TryLoad(Path.Combine(root, "state.json"))?.Entries.Single();
            Assert.NotNull(s);
            Assert.Equal(HoldStatus.NotHeld, s.Status);
            Assert.Contains(s.Modes, m => m.Mode == ModeNames.Placeholder && m.Ok);
            Assert.Contains(s.Modes, m => m.Mode == ModeNames.DenyAcl && m.Ok);
            Assert.Contains(s.Modes, m => m.Mode == ModeNames.BlockLoad && !m.Ok);   // tests never touch App Control
            Assert.True(Directory.Exists(stub));
        }

        // Removing the mode from the config restores the ACL so the temp dir can be cleaned up.
        new LockConfig([]).Save(cfg);
        using var cleanup = new ServiceHost(cfg, new FileLog(Path.Combine(root, "log.txt")));
        cleanup.Start();
    }

    [Fact]
    public void FolderOfAFileIsItsParent()
    {
        var file = Path.Combine(root, "x.dll");
        File.WriteAllText(file, "x");
        Assert.Equal(root, ProtectionManager.FolderOf(file));
        Assert.Equal(root, ProtectionManager.FolderOf(root));
    }

    public void Dispose()
    {
        // Make sure no test leaves a deny ACE behind that would block the cleanup.
        foreach (var path in Directory.EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories).Prepend(root))
        {
            try
            {
                FileSystemSecurity sec = Directory.Exists(path)
                    ? new DirectoryInfo(path).GetAccessControl(AccessControlSections.Access)
                    : new FileInfo(path).GetAccessControl(AccessControlSections.Access);
                _ = sec.RemoveAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.WorldSid, null),
                    FileSystemRights.FullControl, AccessControlType.Deny));
                if (sec is DirectorySecurity ds)
                {
                    new DirectoryInfo(path).SetAccessControl(ds);
                }
                else if (sec is FileSecurity fs)
                {
                    new FileInfo(path).SetAccessControl(fs);
                }
            }
            catch (UnauthorizedAccessException)
            {
                // best effort; the assertion that failed is the interesting part
            }
        }

        Directory.Delete(root, recursive: true);
    }
}
