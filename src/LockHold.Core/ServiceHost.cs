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
    private readonly Lock applyGate = new();
    private FileSystemWatcher? watcher;
    private Timer? timer;
    private string lastProblems = string.Empty;
    private bool stopped;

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
        lock (applyGate)
        {
            if (stopped)
            {
                return;
            }

            stopped = true;
        }

        using (var done = new ManualResetEvent(false))
        {
            // Wait for an in-flight timer callback so it cannot re-acquire handles after release.
            if (timer?.Dispose(done) == true)
            {
                _ = done.WaitOne(TimeSpan.FromSeconds(5));
            }

            timer?.Dispose();   // idempotent; makes the disposal explicit
        }

        watcher?.Dispose();
        lock (applyGate)
        {
            engine.Dispose();
        }

        log.Write("service stop, all locks released");
    }

    public void Dispose()
    {
        Stop();
    }

    /// <summary>
    /// Load + reconcile, serialized. On an unreadable or invalid config the current locks are kept:
    /// releasing everything because of a typo would defeat the purpose of the service.
    /// </summary>
    private void Apply()
    {
        lock (applyGate)
        {
            if (stopped)
            {
                return;
            }

            var problems = new List<string>();
            try
            {
                engine.Reconcile(LockConfig.Load(configFile, problems.Add));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
                                          or System.Text.Json.JsonException or ArgumentException or NotSupportedException)
            {
                problems.Add($"config not applied, keeping current locks: {ex.Message}");
            }

            var joined = string.Join('\n', problems);
            if (joined != lastProblems)
            {
                problems.ForEach(log.Write);
                lastProblems = joined;
            }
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
        w.Deleted += (_, _) => Apply();
        w.Error += (_, e) => log.Write($"config watcher error: {e.GetException().Message}");
        w.EnableRaisingEvents = true;
        return w;
    }
}
