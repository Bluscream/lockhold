using Xunit;

namespace LockHold.Tests;

public sealed class LockEngineTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("lockhold-test-").FullName;
    private readonly List<string> log = [];

    [Fact]
    public void LockedFileCannotBeDeletedOrRenamed()
    {
        var file = Path.Combine(root, "a.bin");
        File.WriteAllText(file, "x");
        using var engine = new LockEngine(log.Add);
        engine.Reconcile(new LockConfig([new LockEntry(file, ShareMode.None)]));

        Assert.Equal(LockState.Locked, LockProbe.Check(file));
        _ = Assert.Throws<IOException>(() => File.Delete(file));
        _ = Assert.Throws<IOException>(() => File.Move(file, file + ".x"));
    }

    [Fact]
    public void LockedFolderCannotBeDeletedOrRenamed()
    {
        var dir = Directory.CreateDirectory(Path.Combine(root, "stub.dll")).FullName;
        using var engine = new LockEngine(log.Add);
        engine.Reconcile(new LockConfig([new LockEntry(dir, ShareMode.None)]));

        Assert.Equal(LockState.Locked, LockProbe.Check(dir));
        _ = Assert.Throws<IOException>(() => Directory.Delete(dir));
        _ = Assert.Throws<IOException>(() => Directory.Move(dir, dir + ".x"));
    }

    [Fact]
    public void ShareReadAllowsReadingButNotWriting()
    {
        var file = Path.Combine(root, "r.bin");
        File.WriteAllText(file, "hello");
        using var engine = new LockEngine(log.Add);
        engine.Reconcile(new LockConfig([new LockEntry(file, ShareMode.Read)]));

        using (var reader = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            Assert.Equal(5, reader.Length);
        }

        _ = Assert.Throws<IOException>(() => File.WriteAllText(file, "nope"));
    }

    [Fact]
    public void RemovingAnEntryReleasesTheLock()
    {
        var file = Path.Combine(root, "b.bin");
        File.WriteAllText(file, "x");
        using var engine = new LockEngine(log.Add);
        engine.Reconcile(new LockConfig([new LockEntry(file, ShareMode.None)]));
        engine.Reconcile(LockConfig.Empty);

        Assert.Equal(0, engine.HeldCount);
        Assert.Equal(LockState.NotLocked, LockProbe.Check(file));
    }

    [Fact]
    public void MissingPathIsLockedOnceItAppears()
    {
        var file = Path.Combine(root, "later.bin");
        using var engine = new LockEngine(log.Add);
        var config = new LockConfig([new LockEntry(file, ShareMode.None)]);
        engine.Reconcile(config);
        Assert.Equal(0, engine.HeldCount);

        File.WriteAllText(file, "x");
        engine.Reconcile(config);
        Assert.Equal(LockState.Locked, LockProbe.Check(file));
    }

    [Fact]
    public void ConfigRoundTrips()
    {
        var cfgFile = Path.Combine(root, "config.json");
        var config = new LockConfig([new LockEntry(@"C:\x\y.dll", ShareMode.Read), new LockEntry(@"C:\z", ShareMode.None)]);
        config.Save(cfgFile);

        var loaded = LockConfig.Load(cfgFile);
        Assert.Equal(config.Entries, loaded.Entries);
        Assert.Contains("\"Read\"", File.ReadAllText(cfgFile), StringComparison.Ordinal);
    }

    public void Dispose() => Directory.Delete(root, recursive: true);
}
