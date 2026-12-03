using Xunit;

namespace LockHold.Tests;

public sealed class ConfigStoreTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("lockhold-store-").FullName;

    private ConfigStore NewStore() => new(Path.Combine(root, "config.json"));

    [Fact]
    public void EditsMadeElsewhereAreNotOverwritten()
    {
        var store = NewStore();
        _ = store.Add([@"C:\a.bin"], ShareMode.None);
        // Someone else (script, second UI) adds an entry behind the UI's back.
        new LockConfig([.. store.Load().Entries, new LockEntry(@"C:\b.bin", ShareMode.Read)]).Save(store.File);

        _ = store.Add([@"C:\c.bin"], ShareMode.None);

        Assert.Equal([@"C:\a.bin", @"C:\b.bin", @"C:\c.bin"], store.Load().Entries.Select(e => e.Path));
    }

    [Fact]
    public void AnInvalidConfigIsNeverReplaced()
    {
        var store = NewStore();
        File.WriteAllText(store.File, "{}");

        _ = Assert.Throws<InvalidDataException>(() => store.Add([@"C:\x.bin"], ShareMode.None));
        Assert.Equal("{}", File.ReadAllText(store.File));
    }

    [Fact]
    public void RemoveReturnsEntriesThatRestoreBringsBack()
    {
        var store = NewStore();
        _ = store.Add([@"C:\a.bin", @"D:\folder"], ShareMode.Read);

        var removed = store.Remove(new HashSet<string>([@"d:\FOLDER"], StringComparer.OrdinalIgnoreCase));
        Assert.Single(store.Load().Entries);

        store.Restore(removed);
        Assert.Equal(2, store.Load().Entries.Count);
        Assert.All(store.Load().Entries, e => Assert.Equal(ShareMode.Read, e.Share));
    }

    [Fact]
    public void AddSkipsDuplicatesAndNormalizes()
    {
        var store = NewStore();
        var added = store.Add([@"C:\x\..\a.bin", @"c:\A.bin", "\"C:\\quoted.bin\""], ShareMode.None);

        Assert.Equal([@"C:\a.bin", @"C:\quoted.bin"], added.Select(e => e.Path));
    }

    [Fact]
    public void RelativePathsAreRejected() =>
        _ = Assert.Throws<ArgumentException>(() => NewStore().Add(["relative.bin"], ShareMode.None));

    [Fact]
    public void UpdateKeepsPositionAndChangesShare()
    {
        var store = NewStore();
        _ = store.Add([@"C:\a", @"C:\b", @"C:\c"], ShareMode.None);

        store.Update(@"C:\b", new LockEntry(@"C:\b2", ShareMode.Read));

        Assert.Equal([@"C:\a", @"C:\b2", @"C:\c"], store.Load().Entries.Select(e => e.Path));
        Assert.Equal(ShareMode.Read, store.Load().Entries[1].Share);
    }

    [Fact]
    public void SettingsSurviveEntryEditsAndRoundTrip()
    {
        var store = NewStore();
        _ = store.Add([@"C:\a"], ShareMode.None);
        store.SetSettings(new LockSettings(BlockShutdown: true));

        _ = store.Add([@"C:\b"], ShareMode.None);
        _ = store.Remove(new HashSet<string>([@"C:\a"], StringComparer.OrdinalIgnoreCase));

        Assert.True(store.Load().Settings.BlockShutdown);
        Assert.Contains("\"BlockShutdown\": true", File.ReadAllText(store.File), StringComparison.Ordinal);
    }

    [Fact]
    public void ConfigWithoutSettingsDefaultsToNotBlocking()
    {
        var store = NewStore();
        File.WriteAllText(store.File, "{\"Entries\":[]}");

        Assert.False(store.Load().Settings.BlockShutdown);
    }

    public void Dispose() => Directory.Delete(root, recursive: true);
}
