using System.Diagnostics;
using System.Security;
using System.Security.Principal;

namespace LockHold;

/// <summary>
/// "Start in tray at logon": a scheduled task for the current user with highest privileges, because a
/// Run key cannot start a requireAdministrator app without a UAC prompt at every logon.
/// </summary>
internal static class TrayAutostart
{
    private const string TaskName = "LockHold UI (tray)";

    internal static bool IsEnabled() => Schtasks("/query", "/tn", TaskName).Code == 0;

    internal static string Enable()
    {
        var exe = Environment.ProcessPath ?? Application.ExecutablePath;
        var user = WindowsIdentity.GetCurrent().Name;
        var xml = Path.Combine(Path.GetTempPath(), $"lockhold-tray-{Guid.NewGuid():N}.xml");
        File.WriteAllText(xml, $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.4" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo><Description>Starts the LockHold window in the tray at logon (shutdown blocking needs it).</Description></RegistrationInfo>
              <Triggers><LogonTrigger><Enabled>true</Enabled><UserId>{SecurityElement.Escape(user)}</UserId></LogonTrigger></Triggers>
              <Principals><Principal id="Author"><UserId>{SecurityElement.Escape(user)}</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
              </Settings>
              <Actions Context="Author"><Exec><Command>{SecurityElement.Escape(exe)}</Command><Arguments>--tray</Arguments></Exec></Actions>
            </Task>
            """, System.Text.Encoding.Unicode);
        try
        {
            var (code, output) = Schtasks("/create", "/tn", TaskName, "/xml", xml, "/f");
            return code == 0 ? "LockHold now starts in the tray at logon" : $"autostart not set: {output.Trim()}";
        }
        finally
        {
            File.Delete(xml);
        }
    }

    internal static string Disable()
    {
        var (code, output) = Schtasks("/delete", "/tn", TaskName, "/f");
        return code == 0 ? "LockHold no longer starts at logon" : $"autostart not removed: {output.Trim()}";
    }

    private static (int Code, string Output) Schtasks(params string[] args)
    {
        var psi = new ProcessStartInfo("schtasks.exe")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var a in args)
        {
            psi.ArgumentList.Add(a);
        }

        using var p = Process.Start(psi) ?? throw new InvalidOperationException("schtasks did not start");
        var output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
        p.WaitForExit();
        return (p.ExitCode, output);
    }
}
