using System.Diagnostics.CodeAnalysis;
using System.Text.Json;

namespace LockHold;

/// <summary>Tray notifications for alerts the service appends to alerts.jsonl, and the ntfy setting.</summary>
internal sealed partial class MainForm
{
    private long alertsOffset = -1;

    private static string AlertsFile => Path.Combine(Paths.DataDir, "alerts.jsonl");

    /// <summary>Shows alerts written since the last call; on first call only remembers the current end.</summary>
    private void ShowNewAlerts()
    {
        if (!File.Exists(AlertsFile))
        {
            return;
        }

        try
        {
            using var stream = new FileStream(AlertsFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (alertsOffset < 0 || stream.Length < alertsOffset)
            {
                alertsOffset = stream.Length;
                return;
            }

            _ = stream.Seek(alertsOffset, SeekOrigin.Begin);
            using var reader = new StreamReader(stream, leaveOpen: true);
            var lines = reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries);
            alertsOffset = stream.Position;
            var alerts = lines.Select(TryParse).OfType<Alert>().ToList();
            if (alerts.Count > 0)
            {
                var a = alerts[^1];
                var more = alerts.Count > 1 ? $" (+{alerts.Count - 1} more)" : string.Empty;
                tray.ShowBalloonTip(8000, "LockHold blocked an attempt",
                    $"{Path.GetFileName(a.Process)} tried to {a.Action}\n{a.Path}\nblocked by {a.BlockedBy}{more}", ToolTipIcon.Warning);
            }
        }
        catch (IOException ex)
        {
            SetMessage($"alerts not readable: {ex.Message}");
        }
    }

    private static Alert? TryParse(string line)
    {
        try
        {
            return JsonSerializer.Deserialize(line, ProtectionJson.Default.Alert);
        }
        catch (JsonException)
        {
            return null;   // a line still being written; it is complete on the next change event
        }
    }

    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "Controls are owned by the prompt form.")]
    private void EditNtfyUrl()
    {
        using var prompt = new Form
        {
            Text = "Notifications via ntfy", FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent,
            MinimizeBox = false, MaximizeBox = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(10),
            AutoScaleMode = AutoScaleMode.Dpi, Font = Font,
        };
        var box = new TextBox { Width = LogicalToDeviceUnits(420), Text = config.Settings.NtfyUrl ?? string.Empty };
        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, AutoSize = true };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
        var layout = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true };
        layout.Controls.AddRange([
            new Label { Text = "ntfy topic URL for alerts (empty = tray notifications only), e.g. https://ntfy.sh/my-secret-topic:", AutoSize = true },
            box, new FlowLayoutPanel { AutoSize = true, Controls = { ok, cancel } },
        ]);
        prompt.Controls.Add(layout);
        prompt.AcceptButton = ok;
        prompt.CancelButton = cancel;
        if (prompt.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        var url = box.Text.Trim();
        if (url.Length > 0 && !(Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "https" or "http"))
        {
            _ = MessageBox.Show(this, "That is not an http(s) URL.", "ntfy", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        Mutate(() => store.SetSettings(config.Settings with { NtfyUrl = url.Length == 0 ? null : url }),
            url.Length == 0 ? "ntfy notifications off" : "ntfy notifications on");
    }
}
