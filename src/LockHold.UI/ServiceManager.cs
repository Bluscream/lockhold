using System.ComponentModel;
using System.ServiceProcess;

namespace LockHold;

internal enum ServiceRunState
{
    NotInstalled,
    Stopped,
    Pending,
    Running,
}

/// <summary>Controls the "LockHold" Windows service. Installing/removing it is the MSI's job.</summary>
internal static class ServiceManager
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    internal static ServiceRunState State()
    {
        try
        {
            using var sc = new ServiceController(Paths.ServiceName);
            return sc.Status switch
            {
                ServiceControllerStatus.Running => ServiceRunState.Running,
                ServiceControllerStatus.Stopped => ServiceRunState.Stopped,
                _ => ServiceRunState.Pending,
            };
        }
        catch (InvalidOperationException)
        {
            return ServiceRunState.NotInstalled;
        }
    }

    internal static Task<string> StartAsync() => Task.Run(() => Control(sc =>
    {
        if (sc.Status != ServiceControllerStatus.Running)
        {
            sc.Start();
            sc.WaitForStatus(ServiceControllerStatus.Running, Timeout);
        }
    }, "protection started"));

    internal static Task<string> StopAsync() => Task.Run(() => Control(sc =>
    {
        if (sc.Status != ServiceControllerStatus.Stopped)
        {
            sc.Stop();
            sc.WaitForStatus(ServiceControllerStatus.Stopped, Timeout);
        }
    }, "protection stopped, all locks released"));

    internal static Task<string> RestartAsync() => Task.Run(() => Control(sc =>
    {
        if (sc.Status != ServiceControllerStatus.Stopped)
        {
            sc.Stop();
            sc.WaitForStatus(ServiceControllerStatus.Stopped, Timeout);
        }

        sc.Start();
        sc.WaitForStatus(ServiceControllerStatus.Running, Timeout);
    }, "protection restarted"));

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
            var inner = ex.InnerException is Win32Exception w ? $": {w.Message}" : string.Empty;
            return $"service action failed: {ex.Message}{inner}";
        }
    }
}
