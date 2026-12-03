namespace LockHold;

/// <summary>Holds the configured locks, reloads on config change and retries missing paths until stopped.</summary>
internal sealed class ServiceHost : IDisposable
{
    // Missing paths cannot be watched cheaply (their parent may not exist either), so they are
    // retried on a timer; config changes are event-driven via FileSystemWatcher.
    private static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(10);

    private readonly string configFile;
    private readonly FileLog log;
    private readonly LockEngine engine;
    private FileSystemWatcher? watcher;
    private Timer? timer;

    internal ServiceHost(string configFile, FileLog log)
    {
        this.configFile = configFile;
        this.log = log;
        engine = new LockEngine(log.Write);
    }

    internal void Start()
    {
        if (string.Equals(configFile, Paths.ConfigFile, StringComparison.OrdinalIgnoreCase))
        {
            DataDir.EnsureSecured(Paths.DataDir);
        }

        log.Write($"service start pid {Environment.ProcessId}, config {configFile}");
        Apply();
        watcher = CreateWatcher();
        timer = new Timer(_ => Apply(), null, RetryInterval, RetryInterval);
    }

    internal void Stop()
    {
        timer?.Dispose();
        timer = null;
        watcher?.Dispose();
        watcher = null;
        engine.Dispose();
        log.Write("service stop, all locks released");
    }

    public void Dispose()
    {
        Stop();
    }

    private void Apply()
    {
        try
        {
            engine.Reconcile(LockConfig.Load(configFile));
        }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or UnauthorizedAccessException)
        {
            log.Write($"config load failed: {ex.Message}");
        }
    }

    private FileSystemWatcher CreateWatcher()
    {
        var dir = Path.GetDirectoryName(configFile) ?? ".";
        _ = Directory.CreateDirectory(dir);
        var w = new FileSystemWatcher(dir, Path.GetFileName(configFile))
        {
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
        };
        w.Changed += (_, _) => Apply();
        w.Created += (_, _) => Apply();
        w.Renamed += (_, _) => Apply();
        w.EnableRaisingEvents = true;
        return w;
    }
}
