using System.Text.Json;
using Microsoft.Win32;

namespace LockHold;

/// <summary>
/// Windows Update "no auto-restart with logged on users" while shutdown blocking is active. The
/// previous value (or its absence) is backed up to a file first and restored exactly afterwards, so
/// LockHold never leaves a policy behind that the owner did not set.
/// </summary>
internal sealed class UpdateRebootPolicy(RegistryKey root, string subKey, string backupFile, Action<string> log)
{
    internal const string ValueName = "NoAutoRebootWithLoggedOnUsers";
    internal const string DefaultSubKey = @"SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate\AU";

    internal void Apply(bool active)
    {
        try
        {
            if (active && !File.Exists(backupFile))
            {
                Engage();
            }
            else if (!active && File.Exists(backupFile))
            {
                Restore();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or JsonException)
        {
            log($"windows update policy not changed: {ex.Message}");
        }
    }

    private void Engage()
    {
        using var key = root.CreateSubKey(subKey, writable: true);
        var previous = key.GetValue(ValueName) is int v ? v : (int?)null;
        File.WriteAllText(backupFile, JsonSerializer.Serialize(previous));
        key.SetValue(ValueName, 1, RegistryValueKind.DWord);
        log($"windows update: no automatic restart while signed in (was {previous?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "not set"})");
    }

    private void Restore()
    {
        var previous = JsonSerializer.Deserialize<int?>(File.ReadAllText(backupFile));
        using (var key = root.CreateSubKey(subKey, writable: true))
        {
            if (previous is { } p)
            {
                key.SetValue(ValueName, p, RegistryValueKind.DWord);
            }
            else
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
            }
        }

        File.Delete(backupFile);
        log("windows update: restart policy restored");
    }
}
