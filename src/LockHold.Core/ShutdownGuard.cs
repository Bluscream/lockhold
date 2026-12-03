using System.Diagnostics.Eventing.Reader;

namespace LockHold;

/// <summary>
/// Service side of "block shutdown while protection is active": cancels countdown shutdowns
/// (User32 event 1074 → AbortSystemShutdown) and sets the Windows Update restart policy. Shutdowns
/// without a countdown are objected to by the UI (WM_QUERYENDSESSION); forced ones cannot be stopped.
/// </summary>
internal sealed class ShutdownGuard : IDisposable
{
    private const string Query = "*[System[Provider[@Name='User32'] and (EventID=1074)]]";
    private readonly Action<string> log;
    private readonly UpdateRebootPolicy policy;
    private readonly Lock gate = new();
    private EventLogWatcher? watcher;
    private bool active;

    internal ShutdownGuard(Action<string> log, UpdateRebootPolicy policy)
    {
        this.log = log;
        this.policy = policy;
    }

    internal bool Active
    {
        get { lock (gate) { return active; } }
    }

    /// <summary>Called after every reconcile: active when the option is on and something is held.</summary>
    internal void Update(bool enabled, int heldCount)
    {
        var now = enabled && heldCount > 0;
        lock (gate)
        {
            if (now == active)
            {
                return;
            }

            active = now;
            if (now)
            {
                StartWatching();
            }
            else
            {
                StopWatching();
            }
        }

        policy.Apply(now);
        log(now ? $"shutdown blocking active ({heldCount} held)" : "shutdown blocking inactive");
    }

    private void StartWatching()
    {
        try
        {
            watcher = new EventLogWatcher(new EventLogQuery("System", PathType.LogName, Query));
            watcher.EventRecordWritten += OnShutdownEvent;
            watcher.Enabled = true;
        }
        catch (Exception ex) when (ex is EventLogException or UnauthorizedAccessException)
        {
            log($"cannot watch for shutdowns: {ex.Message}");
            watcher?.Dispose();
            watcher = null;
        }
    }

    private void StopWatching()
    {
        watcher?.Dispose();
        watcher = null;
    }

    private void OnShutdownEvent(object? sender, EventRecordWrittenEventArgs e)
    {
        using var record = e.EventRecord;
        if (record is null || !Active)
        {
            return;
        }

        var who = record.Properties.Count > 0 ? record.Properties[0].Value?.ToString() : "?";
        var result = ShutdownNative.AbortPendingShutdown();
        log(result switch
        {
            0 => $"shutdown/restart requested by {who} was cancelled (protection active)",
            1116 => $"shutdown/restart requested by {who} had no countdown and could not be cancelled here",
            _ => $"shutdown/restart requested by {who}: cancel failed (Win32 error {result})",
        });
    }

    public void Dispose()
    {
        lock (gate)
        {
            StopWatching();
            if (active)
            {
                active = false;
                policy.Apply(false);
            }
        }
    }
}
