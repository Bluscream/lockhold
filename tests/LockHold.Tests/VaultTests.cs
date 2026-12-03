using System.Diagnostics;
using Xunit;

namespace LockHold.Tests;

/// <summary>
/// ProjFS vault, end to end on a real temp folder (needs the Windows feature "Projected File System").
/// This test process is "not allowed"; cmd.exe plays the allowed program.
/// </summary>
public sealed class VaultTests : IDisposable
{
    private readonly string temp = Directory.CreateTempSubdirectory("lockhold-vault-").FullName;
    private readonly List<string> log = [];
    private readonly string root;
    private readonly string data;
    private VaultGuard? guard;

    public VaultTests()
    {
        root = Directory.CreateDirectory(Path.Combine(temp, "vault")).FullName;
        data = Directory.CreateDirectory(Path.Combine(temp, "data")).FullName;
        File.WriteAllText(Path.Combine(root, "secret.txt"), "top secret");
        _ = Directory.CreateDirectory(Path.Combine(root, "sub"));
        File.WriteAllText(Path.Combine(root, "sub", "inner.txt"), "inner");
    }

    private ModeResult Start(bool visible = false, bool accessible = false)
    {
        guard = new VaultGuard(data, log.Add);
        return guard.Apply(new LockEntry(root, ShareMode.None)
        {
            Vault = true, VaultVisible = visible, VaultAccessible = accessible, AllowedPrograms = ["cmd.exe"],
        });
    }

    private static string Cmd(string command)
    {
        // Raw argument string: cmd does not understand the \" escaping ArgumentList would apply.
        var psi = new ProcessStartInfo("cmd.exe", "/c " + command)
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
        };
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("cmd did not start");
        var output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
        p.WaitForExit();
        return output.Trim();
    }

    [Fact]
    public void HiddenFromOthersVisibleToAllowedAndHiddenAgainAfterUse()
    {
        var r = Start();
        Assert.True(r.Ok, r.Detail);

        Assert.Empty(Directory.EnumerateFileSystemEntries(root));
        Assert.False(File.Exists(Path.Combine(root, "secret.txt")));

        Assert.Equal("top secret", Cmd($"type \"{Path.Combine(root, "secret.txt")}\""));
        Assert.Contains("inner.txt", Cmd($"dir /b /s \"{root}\""), StringComparison.Ordinal);

        Thread.Sleep(3000);   // the cleaner removes the on-disk copy after use
        Assert.False(File.Exists(Path.Combine(root, "secret.txt")));
    }

    [Fact]
    public void ChangesByAllowedProgramsSurviveAndRestoreBringsEverythingBack()
    {
        Assert.True(Start().Ok);
        _ = Cmd($"type \"{Path.Combine(root, "secret.txt")}\" & echo edited> \"{Path.Combine(root, "secret.txt")}\"");
        _ = Cmd($"echo new file> \"{Path.Combine(root, "created.txt")}\"");
        Thread.Sleep(3500);

        guard!.Dispose();
        guard = new VaultGuard(data, log.Add);
        guard.RestoreAllExcept(new HashSet<string>(StringComparer.OrdinalIgnoreCase));

        Assert.Equal("edited", File.ReadAllText(Path.Combine(root, "secret.txt")).Trim());
        Assert.Equal("new file", File.ReadAllText(Path.Combine(root, "created.txt")).Trim());
        Assert.Equal("inner", File.ReadAllText(Path.Combine(root, "sub", "inner.txt")));
        Assert.False(Directory.Exists(Path.Combine(data, "vaults")) && Directory.EnumerateFileSystemEntries(Path.Combine(data, "vaults")).Any());
    }

    [Fact]
    public void VisibleButNotAccessible()
    {
        Assert.True(Start(visible: true, accessible: false).Ok);

        Assert.Contains("secret.txt", Directory.EnumerateFiles(root).Select(Path.GetFileName));
        _ = Assert.ThrowsAny<Exception>(() => File.ReadAllText(Path.Combine(root, "secret.txt")));
    }

    /// <summary>Runs PowerShell code in a separate, not allowed process and returns its output.</summary>
    /// <remarks>ProjFS sends no notifications for the provider process itself (this test process), so
    /// "someone else" must really be another process, exactly as with the service in production.</remarks>
    private static string Other(string script)
    {
        var psi = new ProcessStartInfo("powershell.exe") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in new[] { "-NoProfile", "-NonInteractive", "-Command", script })
        {
            psi.ArgumentList.Add(a);
        }

        using var p = Process.Start(psi) ?? throw new InvalidOperationException("powershell did not start");
        var output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
        p.WaitForExit();
        return output.Trim();
    }

    [Fact]
    public void OthersCannotDeleteOrRenameAndOverwritesAreReverted()
    {
        Assert.True(Start(visible: true, accessible: true).Ok);
        var secret = Path.Combine(root, "secret.txt");

        Assert.Equal("top secret", Other($"Get-Content '{secret}'"));   // accessible: reading is fine
        Assert.Equal("refused", Other($"try {{ Remove-Item '{secret}' -ErrorAction Stop; 'deleted' }} catch {{ 'refused' }}"));
        Assert.Equal("refused", Other($"try {{ Rename-Item '{secret}' 'x.txt' -ErrorAction Stop; 'renamed' }} catch {{ 'refused' }}"));

        // Overwriting cannot be refused beforehand by ProjFS; it is reverted after close and never saved.
        _ = Other($"try {{ Set-Content '{secret}' 'changed by someone else' -ErrorAction Stop }} catch {{ }}");
        Thread.Sleep(3500);
        Assert.Equal("top secret", Cmd($"type \"{secret}\""));
        Assert.True(File.Exists(secret) || Cmd($"dir /b \"{root}\"").Contains("secret.txt", StringComparison.Ordinal));
    }

    public void Dispose()
    {
        try
        {
            guard?.Dispose();
            guard = new VaultGuard(data, log.Add);
            guard.RestoreAllExcept(new HashSet<string>(StringComparer.OrdinalIgnoreCase));
            guard.Dispose();
        }
        finally
        {
            Directory.Delete(temp, recursive: true);
        }
    }
}
