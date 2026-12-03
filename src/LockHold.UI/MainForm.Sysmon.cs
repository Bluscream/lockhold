namespace LockHold;

/// <summary>Installing/removing a LockHold-managed Sysmon for the "No new programs" mode.</summary>
internal sealed partial class MainForm
{
    private static readonly TimeSpan SysmonTimeout = TimeSpan.FromMinutes(2);

    private static string SysmonInstalledExe =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Sysmon64.exe");

    private void SetupSysmon()
    {
        if (SysmonRules.IsInstalled())
        {
            var managed = File.Exists(SysmonRules.MarkerFile(Paths.DataDir));
            _ = MessageBox.Show(this, managed
                    ? "Sysmon is already set up and managed by LockHold."
                    : "Sysmon is already installed with someone else's configuration. LockHold will not replace it; " +
                      "remove it first (Sysmon64 -u) if LockHold should manage Sysmon.",
                "Set up Sysmon", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        var source = FindSysmon();
        if (source is null || MessageBox.Show(this,
                "LockHold will install Microsoft Sysinternals Sysmon (a signed system service and driver) with a configuration " +
                "that logs nothing except blocked files, and will manage its rules for the \"No new programs\" mode.\n\n" +
                $"Source: {source}\n\nInstall Sysmon now?",
                "Set up Sysmon", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
        {
            return;
        }

        var folders = config.Entries.Where(e => e.BlockNewExecutables).Select(e => ProtectionManager.FolderOf(e.Path)).Distinct(StringComparer.OrdinalIgnoreCase);
        File.WriteAllText(SysmonRules.ConfigFile(Paths.DataDir), SysmonRules.BuildConfig(folders));
        var (code, output) = InstallFromStaging(source);
        if (code != 0 || !SysmonRules.IsInstalled())
        {
            _ = MessageBox.Show(this, $"Sysmon was not installed (exit {code}).\n\n{Tail(output)}", "Set up Sysmon", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        File.WriteAllText(SysmonRules.MarkerFile(Paths.DataDir), $"installed by LockHold {DateTime.Now:s} from {source}");
        File.Delete(Path.Combine(Paths.DataDir, "sysmon.json"));   // let the service push its current rules
        Mutate(() => store.SetSettings(config.Settings), "Sysmon set up; the service now manages its rules");
    }

    /// <summary>
    /// Runs the installer from a copy under %SystemRoot%\Temp. Installing straight from a user profile
    /// (e.g. a Scoop folder) fails: the event log service cannot read the manifest there and wevtutil
    /// reports "Event manifest installation failed" (seen with Sysmon 15.22, exit 13). The copy must be
    /// Microsoft-signed; it is deleted afterwards.
    /// </summary>
    private static (int Code, string Output) InstallFromStaging(string source)
    {
        var staging = Directory.CreateDirectory(Path.Combine(Path.GetTempPath().StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows), StringComparison.OrdinalIgnoreCase)
            ? Path.GetTempPath()
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp"), $"LockHold-sysmon-{Guid.NewGuid():N}")).FullName;
        try
        {
            var exe = Path.Combine(staging, "Sysmon64.exe");
            File.Copy(source, exe);
            if (!IsMicrosoftSigned(exe))
            {
                return (-1, $"{source} is not signed by Microsoft; refusing to install it.");
            }

            return ExternalTool.Run(exe, ["-accepteula", "-i", SysmonRules.ConfigFile(Paths.DataDir)], SysmonTimeout);
        }
        finally
        {
            Directory.Delete(staging, recursive: true);
        }
    }

    /// <summary>
    /// Signer is Microsoft and its certificate chain validates. This checks who signed it, not the file
    /// hash; the driver Sysmon installs is verified by the kernel when it loads.
    /// </summary>
    private static bool IsMicrosoftSigned(string file)
    {
        try
        {
#pragma warning disable SYSLIB0057 // CreateFromSignedFile is the only managed way to read the Authenticode signer
            using var signer = System.Security.Cryptography.X509Certificates.X509Certificate.CreateFromSignedFile(file);
#pragma warning restore SYSLIB0057
            using var cert = new System.Security.Cryptography.X509Certificates.X509Certificate2(signer);
            using var chain = new System.Security.Cryptography.X509Certificates.X509Chain();
            return chain.Build(cert) && cert.Subject.Contains("O=Microsoft Corporation", StringComparison.OrdinalIgnoreCase);
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            return false;
        }
    }

    private void RemoveSysmon()
    {
        if (!File.Exists(SysmonRules.MarkerFile(Paths.DataDir)))
        {
            _ = MessageBox.Show(this, "LockHold did not install Sysmon here, so it will not remove it.", "Remove Sysmon",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        if (MessageBox.Show(this, "Uninstall Sysmon? Folders using \"No new programs\" are then no longer protected that way.",
                "Remove Sysmon", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
        {
            return;
        }

        var (code, output) = ExternalTool.Run(SysmonInstalledExe, ["-u", "force"], SysmonTimeout);
        File.Delete(SysmonRules.MarkerFile(Paths.DataDir));
        File.Delete(Path.Combine(Paths.DataDir, "sysmon.json"));
        SetMessage(code == 0 ? "Sysmon removed" : $"Sysmon removal returned {code}: {Tail(output)}");
    }

    /// <summary>Sysmon64.exe on PATH (e.g. a Scoop shim's target) or picked by the user.</summary>
    private string? FindSysmon()
    {
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(dir.Trim(), "Sysmon64.exe");
            var shim = Path.ChangeExtension(candidate, ".shim");
            if (File.Exists(shim) && File.ReadLines(shim).FirstOrDefault(l => l.StartsWith("path", StringComparison.OrdinalIgnoreCase)) is { } line
                && line.Split('=', 2)[1].Trim().Trim('"') is { } target && File.Exists(target))
            {
                return target;
            }

            if (File.Exists(candidate) && !File.Exists(shim))
            {
                return candidate;
            }
        }

        using var dlg = new OpenFileDialog { Title = "Locate Sysmon64.exe (Microsoft Sysinternals)", Filter = "Sysmon64.exe|Sysmon64.exe" };
        return dlg.ShowDialog(this) == DialogResult.OK ? dlg.FileName : null;
    }

    private static string Tail(string s) => s.Length > 500 ? s[^500..] : s;
}
