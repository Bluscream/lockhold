using Microsoft.Win32;
using Xunit;

namespace LockHold.Tests;

/// <summary>The Windows Update policy is engaged and restored exactly (tested on a throwaway HKCU key).</summary>
public sealed class ShutdownPolicyTests : IDisposable
{
    private readonly string subKey = @"Software\LockHoldTest\" + Guid.NewGuid().ToString("N");
    private readonly string root = Directory.CreateTempSubdirectory("lockhold-policy-").FullName;
    private readonly List<string> log = [];

    private UpdateRebootPolicy NewPolicy() =>
        new(Registry.CurrentUser, subKey, Path.Combine(root, "backup.json"), log.Add);

    private object? Value()
    {
        using var key = Registry.CurrentUser.OpenSubKey(subKey);
        return key?.GetValue(UpdateRebootPolicy.ValueName);
    }

    [Fact]
    public void AbsentValueIsSetAndRemovedAgain()
    {
        var policy = NewPolicy();
        policy.Apply(active: true);
        Assert.Equal(1, Value());

        policy.Apply(active: false);
        Assert.Null(Value());
        Assert.False(File.Exists(Path.Combine(root, "backup.json")));
    }

    [Fact]
    public void ExistingValueIsRestoredExactly()
    {
        using (var key = Registry.CurrentUser.CreateSubKey(subKey))
        {
            key.SetValue(UpdateRebootPolicy.ValueName, 0, RegistryValueKind.DWord);
        }

        var policy = NewPolicy();
        policy.Apply(active: true);
        policy.Apply(active: true);   // idempotent: the backup still holds the original 0
        Assert.Equal(1, Value());

        policy.Apply(active: false);
        Assert.Equal(0, Value());
    }

    [Fact]
    public void GuardFollowsSettingAndHeldCount()
    {
        using var guard = new ShutdownGuard(log.Add, NewPolicy());

        guard.Update(enabled: true, heldCount: 0);
        Assert.False(guard.Active);
        guard.Update(enabled: true, heldCount: 2);
        Assert.True(guard.Active);
        Assert.Equal(1, Value());
        guard.Update(enabled: false, heldCount: 2);
        Assert.False(guard.Active);
        Assert.Null(Value());
    }

    public void Dispose()
    {
        Registry.CurrentUser.DeleteSubKeyTree(subKey, throwOnMissingSubKey: false);
        Directory.Delete(root, recursive: true);
    }
}
