using System.ServiceProcess;

namespace LockHold;

/// <summary>
/// LockHold.Service.exe: runs as the Windows service "LockHold" (SCM start), or in the
/// foreground with --console for testing (Ctrl+C releases all locks).
/// </summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        var configFile = ArgValue(args, "--config") ?? Paths.ConfigFile;
        var log = new FileLog(ArgValue(args, "--log") ?? Paths.LogFile);
        if (!args.Contains("--console", StringComparer.OrdinalIgnoreCase))
        {
            using var service = new LockHoldService(configFile, log);
            ServiceBase.Run(service);
            return 0;
        }

        using var host = new ServiceHost(configFile, log);
        using var stop = new ManualResetEventSlim();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Set(); };
        host.Start();
        Console.WriteLine("holding locks; Ctrl+C to release and exit");
        stop.Wait();
        return 0;
    }

    private static string? ArgValue(string[] args, string name)
    {
        var i = Array.FindIndex(args, a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase));
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }
}

internal sealed class LockHoldService : ServiceBase
{
    private readonly ServiceHost host;

    internal LockHoldService(string configFile, FileLog log)
    {
        ServiceName = Paths.ServiceName;
        CanStop = true;
        CanShutdown = true;
        host = new ServiceHost(configFile, log);
    }

    protected override void OnStart(string[] args) => host.Start();

    protected override void OnStop() => host.Stop();

    protected override void OnShutdown() => host.Stop();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            host.Dispose();
        }

        base.Dispose(disposing);
    }
}
