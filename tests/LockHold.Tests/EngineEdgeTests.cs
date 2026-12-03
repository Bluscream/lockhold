using Xunit;

namespace LockHold.Tests;

/// <summary>Regression tests for audit findings: junctions, long paths, log spam, state publishing.</summary>
public sealed class EngineEdgeTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("lockhold-edge-").FullName;
    private readonly List<string> log = [];

    [Fact]
    public void AJunctionIsLockedItselfNotJustItsTarget()
    {
        var target = Directory.CreateDirectory(Path.Combine(root, "target")).FullName;
        var link = Path.Combine(root, "link");
        // A junction needs no privilege (unlike a symlink) and is the case the audit reproduced.
        var psi = new System.Diagnostics.ProcessStartInfo("cmd.exe") { UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in new[] { "/c", "mklink", "/J", link, target })
        {
            psi.ArgumentList.Add(a);
        }

        using (var mk = System.Diagnostics.Process.Start(psi))
        {
            mk?.WaitForExit();
        }

        Assert.True(Directory.Exists(link));
        using var engine = new LockEngine(log.Add);
        engine.Reconcile(new LockConfig([new LockEntry(link, ShareMode.None)]));

        _ = Assert.Throws<IOException>(() => Directory.Delete(link));
        Assert.True(Directory.Exists(link));
    }

    [Fact]
    public void PathsLongerThanMaxPathAreLocked()
    {
        var dir = root;
        while (dir.Length < 320)
        {
            dir = Path.Combine(dir, new string('d', 40));
        }

        _ = Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, "long.bin");
        File.WriteAllText(file, "x");
        using var engine = new LockEngine(log.Add);
        engine.Reconcile(new LockConfig([new LockEntry(file, ShareMode.None)]));

        Assert.Equal(1, engine.HeldCount);
        Assert.Equal(LockState.Locked, LockProbe.Check(file));
    }

    [Fact]
    public void AFailingPathIsLoggedOnceNotOnEveryRetry()
    {
        var file = Path.Combine(root, "busy.bin");
        File.WriteAllText(file, "x");
        using var blocker = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None);
        using var engine = new LockEngine(log.Add);
        var config = new LockConfig([new LockEntry(file, ShareMode.None)]);

        for (var i = 0; i < 5; i++)
        {
            engine.Reconcile(config);
        }

        Assert.Single(log, l => l.StartsWith("failed", StringComparison.Ordinal));
        Assert.Equal(HoldStatus.Failed, engine.Snapshot().Single().Status);
        Assert.Equal(32, engine.Snapshot().Single().Error);
    }

    [Fact]
    public void ServicePublishesPerPathStateForTheUi()
    {
        var held = Path.Combine(root, "held.bin");
        File.WriteAllText(held, "x");
        var missing = Path.Combine(root, "later.bin");
        var cfg = Path.Combine(root, "config.json");
        new LockConfig([new LockEntry(held, ShareMode.None), new LockEntry(missing, ShareMode.None)]).Save(cfg);

        using (var host = new ServiceHost(cfg, new FileLog(Path.Combine(root, "log.txt"))))
        {
            host.Start();
            var state = ServiceState.TryLoad(Path.Combine(root, "state.json"));
            Assert.NotNull(state);
            Assert.Equal(HoldStatus.Held, state.Entries.Single(e => e.Path == held).Status);
            Assert.Equal(HoldStatus.Missing, state.Entries.Single(e => e.Path == missing).Status);
        }

        var after = ServiceState.TryLoad(Path.Combine(root, "state.json"));
        Assert.NotNull(after);
        Assert.Equal(0, after.ProcessId);
        Assert.Empty(after.Entries);
    }

    [Fact]
    public void EngineRefusesWorkAfterDispose()
    {
        var engine = new LockEngine(log.Add);
        engine.Dispose();
        _ = Assert.Throws<ObjectDisposedException>(() => engine.Reconcile(LockConfig.Empty));
    }

    public void Dispose() => Directory.Delete(root, recursive: true);
}
