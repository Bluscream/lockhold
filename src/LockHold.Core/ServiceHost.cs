namespace LockHold;

/// <summary>Holds the configured locks, reloads on config change and retries missing paths until stopped.</summary>
internal sealed class ServiceHost : IDisposable
{
    // Missing paths cannot be watched cheaply (their parent may not exist either), so they are
    // retried on a timer; config changes are event-driven via FileSystemWatcher.
    private static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(10);

    private readonly string configFile;
    private readonly string stateFile;
    private readonly FileLog log;
    private readonly LockEngine engine;
    private readonly ShutdownGuard? shutdownGuard;
    private readonly ProtectionManager protections;
    private readonly Lock applyGate = new();
    private LockConfig lastConfig = LockConfig.Empty;
    private FileSystemWatcher? watcher;
    private Timer? timer;
    private string lastProblems = string.Empty;
    private string lastState = string.Empty;
    private bool stopped;

    internal ServiceHost(string configFile, FileLog log)
    {
        this.configFile = configFile;
        stateFile = Path.Combine(Path.GetDirectoryName(configFile) ?? ".", "state.json");
        this.log = log;
        engine = new LockEngine(log.Write);
        // Only the real service touches machine-wide behaviour (shutdown, Windows Update, App Control,
        // Sysmon); tests and --console runs with their own config never do.
        var realService = string.Equals(configFile, Paths.ConfigFile, StringComparison.OrdinalIgnoreCase);
        protections = new ProtectionManager(Path.GetDirectoryName(configFile) ?? ".", log.Write, systemWide: realService);
        if (realService)
        {
            var policy = new UpdateRebootPolicy(Microsoft.Win32.Registry.LocalMachine, UpdateRebootPolicy.DefaultSubKey,
                Path.Combine(Paths.DataDir, "wu-policy-backup.json"), log.Write);
            shutdownGuard = new ShutdownGuard(log.Write, policy);
        }
    }

    internal void Start()
    {
        if (string.Equals(configFile, Paths.ConfigFile, StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                DataDir.EnsureSecured(Paths.DataDir);
            }
            catch (Exception ex) when (ex is InvalidOperationException or UnauthorizedAccessException or IOException)
            {
                log.Write($"service refuses to start: {ex.Message}");
                throw;
            }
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
            shutdownGuard?.Dispose();   // restores the update policy before the locks go
            engine.Dispose();
            PublishState();
        }

        log.Write("service stop, all locks released");
    }

    public void Dispose()
    {
        Stop();
        engine.Dispose();   // already disposed by Stop; idempotent, keeps ownership explicit
        shutdownGuard?.Dispose();
        protections.Dispose();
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
                var config = LockConfig.Load(configFile, problems.Add);
                protections.ApplyPerPath(config);   // placeholders first, so the handle holds them
                engine.Reconcile(config with { Entries = [.. config.Entries.Where(e => e.Hold)] });
                protections.ApplySystemWide(config);
                shutdownGuard?.Update(config.Settings.BlockShutdown, engine.HeldCount);
                lastConfig = config;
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

            PublishState();
        }
    }

    /// <summary>Writes state.json when the per-path status changed (the UI watches that file).</summary>
    private void PublishState()
    {
        var held = engine.Snapshot().ToDictionary(e => e.Path, StringComparer.OrdinalIgnoreCase);
        var entries = stopped ? [] : lastConfig.Entries.Select(e =>
            (held.TryGetValue(e.Path, out var s) ? s : NotHeld(e.Path)) with { Modes = protections.ResultsFor(e.Path) }).ToList();
        var key = string.Join('\n', entries.Select(e =>
            $"{e.Path}|{e.Status}|{e.Error}|{e.Since:O}|{string.Join(';', e.Modes.Select(m => $"{m.Mode}:{m.Ok}:{m.Detail}"))}"));
        if (key == lastState && File.Exists(stateFile))
        {
            return;
        }

        try
        {
            new ServiceState(stopped ? 0 : Environment.ProcessId, DateTime.Now, entries).Save(stateFile);
            lastState = key;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log.Write($"state.json not written: {ex.Message}");
        }
    }

    private static EntryStatus NotHeld(string path) =>
        new(path, HoldStatus.NotHeld, 0, DateTime.MinValue, Native.Attributes(path) is { } a && LockProbe.IsDirectory(a));   // fixed timestamp: no state.json churn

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
