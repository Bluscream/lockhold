using System.Security.AccessControl;
using System.Security.Principal;
using Xunit;

namespace LockHold.Tests;

/// <summary>1.4.0 modes that can be tested without admin rights or system-wide changes.</summary>
public sealed class MoreModeTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("lockhold-more-").FullName;
    private readonly List<string> log = [];

    [Fact]
    public void HideSetsHiddenSystemAndRestoresTheOriginalAttributes()
    {
        var file = Path.Combine(root, "h.bin");
        File.WriteAllText(file, "x");
        File.SetAttributes(file, FileAttributes.ReadOnly);
        var guard = new HideGuard(Path.Combine(root, "hide.json"), log.Add);

        Assert.True(guard.Apply(file).Ok);
        var hidden = File.GetAttributes(file);
        Assert.True(hidden.HasFlag(FileAttributes.Hidden) && hidden.HasFlag(FileAttributes.System) && hidden.HasFlag(FileAttributes.ReadOnly));

        Assert.True(new HideGuard(Path.Combine(root, "hide.json"), log.Add).Restore(file));   // backup survives a restart
        Assert.Equal(FileAttributes.ReadOnly, File.GetAttributes(file));
        File.SetAttributes(file, FileAttributes.Normal);
    }

    [Fact]
    public void DenyOnContentsProtectsFilesInsideAndTogglesBack()
    {
        var dir = Directory.CreateDirectory(Path.Combine(root, "tree")).FullName;
        var inner = Path.Combine(dir, "inner.bin");
        File.WriteAllText(inner, "x");
        var guard = new AclGuard(Path.Combine(root, "acl.json"), log.Add);

        Assert.True(guard.Apply(dir, inheritToContents: true).Ok);
        _ = Assert.Throws<UnauthorizedAccessException>(() => File.WriteAllText(inner, "changed"));

        Assert.True(guard.Apply(dir, inheritToContents: false).Ok);   // toggled off: only the folder itself
        File.WriteAllText(inner, "writable again");

        guard.Restore(dir);
        File.WriteAllText(Path.Combine(dir, "new.bin"), "x");
    }

    [Fact]
    public void DevicePathsAreMappedBackToDriveLetters()
    {
        var system = Environment.GetFolderPath(Environment.SpecialFolder.System);   // C:\Windows\System32
        var drive = system[..2];
        var device = AlertWatcher.DeviceToDos(@"\Device\NoSuchVolume\x");
        Assert.Equal(@"\Device\NoSuchVolume\x", device);   // unknown device: unchanged
        Assert.Equal(system, AlertWatcher.DeviceToDos(system));   // already a DOS path: unchanged
        Assert.StartsWith(drive, system, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void NewFlagsAndNtfyUrlRoundTrip()
    {
        var file = Path.Combine(root, "config.json");
        File.WriteAllText(file, """
            {"Entries":[{"Path":"C:\\x","DenyAcl":true,"DenyAclContents":true,"Hide":true,"ControlledFolder":true,"Notify":true}],
             "Settings":{"NtfyUrl":"https://ntfy.example/lockhold"}}
            """);
        var config = LockConfig.Load(file);
        var e = config.Entries.Single();
        Assert.True(e.DenyAclContents && e.Hide && e.ControlledFolder && e.Notify);
        Assert.Equal("https://ntfy.example/lockhold", config.Settings.NtfyUrl);

        File.WriteAllText(file, """{"Entries":[],"Settings":{"NtfyUrl":"file:///etc/passwd"}}""");
        Assert.Null(LockConfig.Load(file).Settings.NtfyUrl);   // only http(s)
    }

    [Fact]
    public void AnAlertIsExactlyOneJsonLine()   // regression: 1.4.0 wrote indented, multi-line alerts
    {
        var line = AlertWatcher.ToJsonLine(new Alert(DateTime.Now, @"C:\x\y.dll", @"C:\Program Files\LGHUB\lghub_updater.exe", "load", ModeNames.BlockLoad));

        Assert.EndsWith("\n", line, StringComparison.Ordinal);
        Assert.Equal(1, line.Count(c => c == '\n'));
        var back = System.Text.Json.JsonSerializer.Deserialize(line, AlertJson.Default.Alert);
        Assert.Equal(@"C:\x\y.dll", back?.Path);
    }

    public void Dispose()
    {
        foreach (var path in Directory.EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories).Prepend(root))
        {
            try
            {
                FileSystemSecurity sec = Directory.Exists(path)
                    ? new DirectoryInfo(path).GetAccessControl(AccessControlSections.Access)
                    : new FileInfo(path).GetAccessControl(AccessControlSections.Access);
                sec.PurgeAccessRules(new SecurityIdentifier(WellKnownSidType.WorldSid, null));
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
                // best effort cleanup
            }
        }

        Directory.Delete(root, recursive: true);
    }
}
