using Xunit;

namespace LockHold.Tests;

/// <summary>Regression tests for the 1.0.0 crash: valid-but-unexpected JSON killed the service.</summary>
public sealed class ConfigTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("lockhold-cfg-").FullName;

    private string Write(string json)
    {
        var file = Path.Combine(root, "config.json");
        File.WriteAllText(file, json);
        return file;
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"Entries\":null}")]
    [InlineData("null")]
    public void ConfigWithoutEntriesListIsRejected(string json) =>
        _ = Assert.Throws<InvalidDataException>(() => LockConfig.Load(Write(json)));

    [Fact]
    public void BadEntriesAreSkippedAndReported()
    {
        var good = Path.Combine(root, "ok.bin");
        var json = $$"""
            {"Entries":[null,{"Share":"Read"},{"Path":""},{"Path":"relative\\x.bin"},
                        {"Path":{{System.Text.Json.JsonSerializer.Serialize(good)}}}]}
            """;
        var problems = new List<string>();

        var config = LockConfig.Load(Write(json), problems.Add);

        Assert.Equal([new LockEntry(good, ShareMode.None)], config.Entries);
        Assert.Equal(4, problems.Count);   // null, no path, empty path, relative path
    }

    [Fact]
    public void PropertyNamesAreCaseInsensitive()
    {
        var good = Path.Combine(root, "ok.bin");
        var json = $$"""{"entries":[{"path":{{System.Text.Json.JsonSerializer.Serialize(good)}},"share":"Read"}]}""";

        var config = LockConfig.Load(Write(json));

        Assert.Equal([new LockEntry(good, ShareMode.Read)], config.Entries);
    }

    [Fact]
    public void DifferentSpellingsOfOnePathAreDeduplicated()
    {
        var a = Path.Combine(root, "dup.bin");
        var b = Path.Combine(root, ".", "DUP.bin");
        var json = $$"""{"Entries":[{"Path":{{System.Text.Json.JsonSerializer.Serialize(a)}}},{"Path":{{System.Text.Json.JsonSerializer.Serialize(b)}}}]}""";

        Assert.Single(LockConfig.Load(Write(json)).Entries);
    }

    [Fact]
    public void ServiceKeepsItsLocksWhenTheConfigBecomesInvalid()
    {
        var file = Path.Combine(root, "held.bin");
        File.WriteAllText(file, "x");
        var cfg = Path.Combine(root, "config.json");
        new LockConfig([new LockEntry(file, ShareMode.None)]).Save(cfg);
        using var host = new ServiceHost(cfg, new FileLog(Path.Combine(root, "log.txt")));
        host.Start();
        Assert.Equal(LockState.Locked, LockProbe.Check(file));

        foreach (var bad in new[] { "{}", "{\"Entries\":[null]}", "not json" })
        {
            File.WriteAllText(cfg, bad);
            Thread.Sleep(300);   // let the watcher fire
            Assert.Equal(LockState.Locked, LockProbe.Check(file));
        }
    }

    [Fact]
    public void SaveRetriesWhileTheServiceBrieflyReadsTheConfig()
    {
        var cfg = Path.Combine(root, "config.json");
        LockConfig.Empty.Save(cfg);
        using var reader = new FileStream(cfg, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var release = new Timer(_ => reader.Dispose(), null, 200, Timeout.Infinite);   // double dispose is a no-op

        new LockConfig([new LockEntry(@"C:\x.bin", ShareMode.None)]).Save(cfg);

        Assert.Single(LockConfig.Load(cfg).Entries);
        Assert.Empty(Directory.GetFiles(root, "*.tmp"));
    }

    [Fact]
    public void ListWithOnlyUnusableEntriesIsRejected() =>
        _ = Assert.Throws<InvalidDataException>(() => LockConfig.Load(Write("{\"Entries\":[null,{\"Path\":\"rel\"}]}")));

    public void Dispose() => Directory.Delete(root, recursive: true);
}
