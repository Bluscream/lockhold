using System.Diagnostics.Eventing.Reader;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace LockHold;

/// <summary>One blocked attempt, as shown to the user.</summary>
internal sealed record Alert(DateTime Time, string Path, string Process, string Action, string BlockedBy);

/// <summary>
/// "Notify" mode, part 2: watches the logs that record blocks (event-driven, no polling) and reports
/// attempts against entries with Notify on: App Control load refusals (CodeIntegrity 3077), executables
/// removed by Sysmon (27) and refused file access (Security 4656, see AuditGuard). Each alert goes to the
/// log, to alerts.jsonl (the UI shows it as a tray notification) and optionally to an ntfy topic.
/// </summary>
internal sealed partial class AlertWatcher : IDisposable
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };
    private static readonly TimeSpan Dedupe = TimeSpan.FromMinutes(1);
    private readonly string alertsFile;
    private readonly Action<string> log;
    private readonly List<EventLogWatcher> watchers = [];
    private readonly Dictionary<string, DateTime> recent = [];
    private readonly Lock gate = new();
    private IReadOnlyList<string> paths = [];
    private string? ntfyUrl;

    internal AlertWatcher(string dataDir, Action<string> log)
    {
        alertsFile = Path.Combine(dataDir, "alerts.jsonl");
        this.log = log;
    }

    internal void Update(IReadOnlyList<string> notifyPaths, string? ntfy)
    {
        lock (gate)
        {
            paths = notifyPaths;
            ntfyUrl = ntfy;
            if (paths.Count > 0 && watchers.Count == 0)
            {
                Watch("Microsoft-Windows-CodeIntegrity/Operational", "*[System[(EventID=3077)]]", OnCodeIntegrity);
                Watch("Microsoft-Windows-Sysmon/Operational", "*[System[(EventID=27)]]", OnSysmon);
                Watch("Security", "*[System[(EventID=4656) and band(Keywords,4503599627370496)]]", OnAuditFailure);
            }
            else if (paths.Count == 0)
            {
                watchers.ForEach(w => w.Dispose());
                watchers.Clear();
            }
        }
    }

    private void Watch(string logName, string query, Action<EventRecord> handler)
    {
        try
        {
            var w = new EventLogWatcher(new EventLogQuery(logName, PathType.LogName, query));
            w.EventRecordWritten += (_, e) =>
            {
                using var r = e.EventRecord;
                if (r is not null)
                {
                    handler(r);
                }
            };
            w.Enabled = true;
            watchers.Add(w);
        }
        catch (Exception ex) when (ex is EventLogException or UnauthorizedAccessException)
        {
            log($"notify: cannot watch {logName} ({ex.Message}); alerts from it are unavailable");
        }
    }

    private void OnCodeIntegrity(EventRecord r) =>
        Raise(DeviceToDos(Prop(r, 1)), DeviceToDos(Prop(r, 3)), "load as program/DLL", ModeNames.BlockLoad);

    private void OnSysmon(EventRecord r) =>
        Raise(Prop(r, 6), Prop(r, 5), "create an executable", ModeNames.BlockNewExecutables);

    private void OnAuditFailure(EventRecord r) =>
        Raise(DeviceToDos(Prop(r, 6)), Prop(r, 15), "write/delete/change", ModeNames.DenyAcl);

    private static string Prop(EventRecord r, int i) => r.Properties.Count > i ? r.Properties[i].Value?.ToString() ?? string.Empty : string.Empty;

    private void Raise(string target, string process, string action, string blockedBy)
    {
        string? match;
        string? ntfy;
        lock (gate)
        {
            match = paths.FirstOrDefault(p => target.Equals(p, StringComparison.OrdinalIgnoreCase)
                || target.StartsWith(p.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase));
            ntfy = ntfyUrl;
            var key = $"{match}|{process}|{blockedBy}";
            if (match is null || (recent.TryGetValue(key, out var last) && DateTime.Now - last < Dedupe))
            {
                return;
            }

            recent[key] = DateTime.Now;
        }

        var alert = new Alert(DateTime.Now, target, process, action, blockedBy);
        log($"ALERT {Path.GetFileName(process)} tried to {action} {target} (blocked by {blockedBy})");
        try
        {
            File.AppendAllText(alertsFile, ToJsonLine(alert));
        }
        catch (IOException ex)
        {
            log($"notify: alerts.jsonl not written: {ex.Message}");
        }

        if (ntfy is not null)
        {
            _ = PostAsync(ntfy, alert);
        }
    }

    /// <summary>One alert as one line of alerts.jsonl.</summary>
    internal static string ToJsonLine(Alert alert) => JsonSerializer.Serialize(alert, AlertJson.Default.Alert) + "\n";

    private async Task PostAsync(string url, Alert alert)
    {
        try
        {
            using var content = new StringContent($"{Path.GetFileName(alert.Process)} tried to {alert.Action}\n{alert.Path}\n(blocked by {alert.BlockedBy})", Encoding.UTF8);
            content.Headers.Add("Title", "LockHold blocked an attempt");
            content.Headers.Add("Tags", "lock");
            using var response = await Http.PostAsync(new Uri(url), content).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException)
        {
            log($"notify: ntfy POST failed: {ex.Message}");
        }
    }

    /// <summary>\Device\HarddiskVolume3\x → C:\x (CodeIntegrity and the Security log report NT device paths).</summary>
    internal static string DeviceToDos(string path)
    {
        if (!path.StartsWith(@"\Device\", StringComparison.OrdinalIgnoreCase))
        {
            return path;
        }

        foreach (var drive in DriveInfo.GetDrives())
        {
            var letter = drive.Name[..2];
            var buffer = new char[1024];
            var len = QueryDosDevice(letter, buffer, (uint)buffer.Length);
            if (len == 0)
            {
                continue;
            }

            var device = new string(buffer, 0, Array.IndexOf(buffer, '\0'));
            if (path.StartsWith(device + "\\", StringComparison.OrdinalIgnoreCase))
            {
                return letter + path[device.Length..];
            }
        }

        return path;
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", EntryPoint = "QueryDosDeviceW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial uint QueryDosDevice(string device, [Out] char[] target, uint max);

    public void Dispose()
    {
        lock (gate)
        {
            watchers.ForEach(w => w.Dispose());
            watchers.Clear();
        }
    }
}
