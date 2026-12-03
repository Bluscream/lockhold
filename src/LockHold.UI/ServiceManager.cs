using System.ComponentModel;
using System.ServiceProcess;

namespace LockHold;

/// <summary>Controls the "LockHold" Windows service. Installing/removing it is the MSI's job.</summary>
internal static class ServiceManager
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    internal static string State()
    {
        try
        {
            using var sc = new ServiceController(Paths.ServiceName);
            return sc.Status.ToString();
        }
        catch (InvalidOperationException)
        {
            return "not installed (run the LockHold MSI)";
        }
    }

    internal static string Start() => Control(sc =>
    {
        sc.Start();
        sc.WaitForStatus(ServiceControllerStatus.Running, Timeout);
    }, "started");

    internal static string Stop() => Control(sc =>
    {
        sc.Stop();
        sc.WaitForStatus(ServiceControllerStatus.Stopped, Timeout);
    }, "stopped, locks released");

    internal static string Restart()
    {
        var stopped = Stop();
        return stopped.StartsWith("failed", StringComparison.Ordinal) ? stopped : Start();
    }

    private static string Control(Action<ServiceController> action, string ok)
    {
        try
        {
            using var sc = new ServiceController(Paths.ServiceName);
            action(sc);
            return ok;
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or System.ServiceProcess.TimeoutException)
        {
            return $"failed: {ex.Message}";
        }
    }
}
