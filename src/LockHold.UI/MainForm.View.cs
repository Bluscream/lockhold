using System.ComponentModel;
using System.Globalization;

namespace LockHold;

internal sealed partial class MainForm
{
    private const string Yes = "✓";
    private const string No = "✗";
    private const string Unknown = "–";

    private void StartWatching()
    {
        if (!Directory.Exists(Paths.DataDir))
        {
            return;   // created by the MSI/service; PollService retries via RefreshAll when it appears
        }

        dataWatcher.Path = Paths.DataDir;
        dataWatcher.SynchronizingObject = this;
        dataWatcher.Changed += (_, e) => OnDataFileChanged(e.Name);
        dataWatcher.Created += (_, e) => OnDataFileChanged(e.Name);
        dataWatcher.Renamed += (_, e) => OnDataFileChanged(e.Name);
        dataWatcher.EnableRaisingEvents = true;
    }

    private void OnDataFileChanged(string? name)
    {
        switch (name?.ToUpperInvariant())
        {
            case "CONFIG.JSON":
                ReloadConfig();
                break;
            case "STATE.JSON":
                ReloadState();
                break;
            case "LOCKHOLD.LOG":
                TailLog();
                break;
            case "ALERTS.JSONL":
                ShowNewAlerts();
                break;
        }
    }

    private void RefreshAll()
    {
        if (!dataWatcher.EnableRaisingEvents)
        {
            StartWatching();
        }

        ReloadConfig();
        ReloadState();
        PollService();
        TailLog();
    }

    private void ReloadConfig()
    {
        try
        {
            config = store.Load();
            configReadable = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
        {
            configReadable = false;
            banner.Text = $"⚠  config.json cannot be used ({ex.Message}). Editing is disabled until it is fixed; the service keeps its current locks.";
        }

        UpdateRows();
        UpdateBanner();
        UpdateCommandState();
    }

    private void ReloadState()
    {
        state = ServiceState.TryLoad(Paths.StateFile) ?? state;
        UpdateRows();
        UpdateStatusBar();
    }

    /// <summary>
    /// The SCM offers no change notification without WMI, so its state is polled every 2 s; the query
    /// is a cheap local call. Files (config, state, log) are event-driven via FileSystemWatcher.
    /// </summary>
    private void PollService()
    {
        var now = ServiceManager.State();
        if (now != runState)
        {
            runState = now;
            ReloadState();
            UpdateBanner();
        }

        UpdateStatusBar();
        UpdateCommandState();
    }

    /// <summary>Updates rows in place; rebuilds only when the set/order of paths changed.</summary>
    private void UpdateRows()
    {
        var entries = config.Entries;
        var sameShape = list.Items.Count == entries.Count
            && entries.Select((e, i) => string.Equals(PathOf(list.Items[i]), e.Path, StringComparison.OrdinalIgnoreCase)).All(x => x);
        list.BeginUpdate();
        try
        {
            if (!sameShape)
            {
                RebuildRows(entries);
            }

            for (var i = 0; i < entries.Count; i++)
            {
                ApplyRow(list.Items[i], i, entries[i]);
            }
        }
        finally
        {
            list.EndUpdate();
        }

        emptyHint.Visible = entries.Count == 0;
    }

    private void RebuildRows(IReadOnlyList<LockEntry> entries)
    {
        var selected = SelectedPaths();
        var top = list.TopItem is { } t ? PathOf(t) : null;
        list.Items.Clear();
        foreach (var e in entries)
        {
            var item = new ListViewItem(new string[8]) { Tag = e.Path, Selected = selected.Contains(e.Path) };
            _ = list.Items.Add(item);
        }

        if (top is not null && list.Items.Cast<ListViewItem>().FirstOrDefault(i => PathOf(i) == top) is { } again)
        {
            list.TopItem = again;
        }
    }

    private void ApplyRow(ListViewItem item, int index, LockEntry entry)
    {
        var reporting = state is { ProcessId: > 0 };
        var s = reporting ? state?.Entries.FirstOrDefault(x => string.Equals(x.Path, entry.Path, StringComparison.OrdinalIgnoreCase)) : null;
        var serviceUp = runState == ServiceRunState.Running;
        var held = serviceUp && s?.Status == HoldStatus.Held;
        var aclOk = s?.Modes.Any(m => m.Mode == ModeNames.DenyAcl && m.Ok) == true;
        var protectedNow = held || (serviceUp && reporting && s is not null && s.Modes.Count > 0 && s.Modes.All(m => m.Ok));
        var (image, text, tip) = Describe(entry, s, serviceUp, reporting);
        string[] cells =
        [
            (index + 1).ToString(CultureInfo.CurrentCulture),
            entry.Path,
            s is null ? Unknown : s.Status == HoldStatus.Missing ? "—" : s.IsDirectory ? "Folder" : "File",
            ModeTags(entry),
            // For everyone except a vault's allowed programs.
            !protectedNow ? Unknown : (held && entry.Share != ShareMode.Read) || (entry.Vault && !entry.VaultAccessible) ? No : Yes,
            !protectedNow ? Unknown : held || aclOk || entry.Vault ? No : Yes,
            !protectedNow ? Unknown : held || entry.Vault ? No : Yes,
            text,
        ];
        for (var c = 0; c < cells.Length; c++)
        {
            if (item.SubItems[c].Text != cells[c])
            {
                item.SubItems[c].Text = cells[c];
            }
        }

        item.ImageKey = image;
        var modeLines = s?.Modes.Select(m => $"{(m.Ok ? "✓" : "✗")} {m.Mode}: {m.Detail}") ?? [];
        item.ToolTipText = string.Join("\n", new[] { entry.Path, tip }.Concat(modeLines));
        item.ForeColor = protectedNow ? SystemColors.WindowText : SystemColors.GrayText;
    }

    private static string ModeTags(LockEntry e) => string.Join(" · ", new[]
    {
        e.Hold ? ModeNames.Hold : null,
        e.DenyAcl ? ModeNames.DenyAcl : null,
        e.Placeholder ? ModeNames.Placeholder : null,
        e.BlockLoad ? ModeNames.BlockLoad : null,
        e.BlockNewExecutables ? ModeNames.BlockNewExecutables : null,
        e.Hide ? ModeNames.Hide : null,
        e.ControlledFolder ? ModeNames.ControlledFolder : null,
        e.Notify ? ModeNames.Notify : null,
        e.Vault ? ModeNames.Vault : null,
    }.OfType<string>());

    /// <summary>A failing mode wins over the handle status, so problems are never hidden behind "Held".</summary>
    private (string Image, string Text, string Tip) Describe(LockEntry entry, EntryStatus? s, bool serviceUp, bool reporting)
    {
        if (serviceUp && reporting && s?.Modes.FirstOrDefault(m => !m.Ok) is { } bad)
        {
            return ("failed", $"{bad.Mode}: {bad.Detail}", "One of the chosen protections is not in effect (details below).");
        }

        if (serviceUp && reporting && !entry.Hold && s is not null)
        {
            return ("held", "Protected", "All chosen protections are in effect (details below).");
        }

        return DescribeHold(s, serviceUp, reporting);
    }

    private (string Image, string Text, string Tip) DescribeHold(EntryStatus? s, bool serviceUp, bool reporting)
    {
        if (!serviceUp)
        {
            var why = runState switch
            {
                ServiceRunState.NotInstalled => "service not installed",
                ServiceRunState.Pending => "service starting or stopping",
                _ => "protection stopped",
            };
            return ("off", $"Not held ({why})", "Start protection (System menu) to hold this path.");
        }

        if (!reporting)
        {
            return ("waiting", "Unknown (no report from the service yet)",
                "The service is running but has not written state.json; it does so after its next start or config change.");
        }

        return s?.Status switch
        {
            HoldStatus.Held => ("held", $"Held since {s.Since:HH:mm}", $"Held since {s.Since:g}. Writing, renaming and deleting are blocked."),
            HoldStatus.Missing => ("waiting", "Waiting (does not exist yet)", "Locked automatically as soon as it appears (checked every 10 s)."),
            HoldStatus.Failed => ("failed", $"Failed: {Win32Text(s.Error)}", $"Win32 error {s.Error}; the service retries every 10 s."),
            _ => ("waiting", "Pending…", "The service has not processed this entry yet."),
        };
    }

    private static string Win32Text(int code) => code switch
    {
        32 => "in use by another program",
        5 => "access denied",
        _ => new Win32Exception(code).Message,
    };

    private void UpdateStatusBar()
    {
        var (text, color) = runState switch
        {
            ServiceRunState.Running => ("Running", Glyphs.Green),
            ServiceRunState.Stopped => ("Stopped", Glyphs.Red),
            ServiceRunState.Pending => ("Starting/stopping…", Glyphs.Amber),
            _ => ("Service not installed", Glyphs.Red),
        };
        serviceStatus.Text = $"●  {text}";
        serviceStatus.ForeColor = color;
        var held = runState == ServiceRunState.Running ? state?.Entries.Count(e => e.Status == HoldStatus.Held) ?? 0 : 0;
        heldStatus.Text = $"{held} of {config.Entries.Count} held{(ShutdownBlockingActive ? " · blocking shutdown" : string.Empty)}";
        UpdateShutdownBlock(held);
    }

    private void UpdateBanner()
    {
        if (configReadable && runState == ServiceRunState.NotInstalled)
        {
            banner.Text = "⚠  The LockHold service is not installed, so nothing is held. Install it with the LockHold MSI.";
        }

        banner.Visible = !configReadable || runState == ServiceRunState.NotInstalled;
    }

    private void SetMessage(string text) =>
        messageStatus.Text = $"{DateTime.Now:HH:mm:ss}  {text}";
}
