namespace LockHold;

internal sealed partial class MainForm
{
    private IReadOnlyList<LockEntry> lastRemoved = [];

    private void AddViaDialog(bool folder)
    {
        if (folder)
        {
            using var dlg = new FolderBrowserDialog { Description = "Folder to hold (the folder itself, not its contents)" };
            if (dlg.ShowDialog(this) == DialogResult.OK)
            {
                AddPaths([dlg.SelectedPath], "added");
            }

            return;
        }

        using var entry = new EntryDialog("Add file or folder", null);
        if (entry.ShowDialog(this) == DialogResult.OK && entry.Result is { } result)
        {
            Mutate(() => store.Add([result.Path], result.Share), "added 1 entry");
        }
    }

    private void AddPaths(IEnumerable<string> paths, string verb)
    {
        var list = paths.ToList();
        if (list.Count == 0 || !configReadable)
        {
            return;
        }

        Mutate(() =>
        {
            var added = store.Add(list, ShareMode.None);
            SetMessage(added.Count == 0 ? "already in the list" : $"{verb} {added.Count} entr{(added.Count == 1 ? "y" : "ies")}");
        }, null);
    }

    private void PasteFromClipboard()
    {
        if (Clipboard.ContainsFileDropList())
        {
            AddPaths(Clipboard.GetFileDropList().Cast<string>(), "pasted");
        }
        else if (Clipboard.ContainsText())
        {
            AddPaths(Clipboard.GetText().Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), "pasted");
        }
    }

    private void EditSelected()
    {
        if (list.SelectedItems.Count != 1 || !configReadable)
        {
            return;
        }

        var path = PathOf(list.SelectedItems[0]);
        var current = config.Entries.FirstOrDefault(e => string.Equals(e.Path, path, StringComparison.OrdinalIgnoreCase));
        using var dlg = new EntryDialog("Edit entry", current);
        if (dlg.ShowDialog(this) == DialogResult.OK && dlg.Result is { } updated)
        {
            Mutate(() => store.Update(path, updated), "entry updated");
        }
    }

    private void RemoveSelected()
    {
        var paths = SelectedPaths();
        if (paths.Count == 0)
        {
            return;
        }

        Mutate(() =>
        {
            lastRemoved = store.Remove(paths);
            SetMessage($"removed {lastRemoved.Count} entr{(lastRemoved.Count == 1 ? "y" : "ies")}, Ctrl+Z to undo");
        }, null);
    }

    private void UndoRemove()
    {
        if (lastRemoved.Count == 0)
        {
            return;
        }

        var restore = lastRemoved;
        Mutate(() => store.Restore(restore), $"restored {restore.Count} entr{(restore.Count == 1 ? "y" : "ies")}");
        lastRemoved = [];
        UpdateCommandState();
    }

    /// <summary>Every edit is read-modify-write on the file; a failure never touches the config.</summary>
    private void Mutate(Action change, string? message)
    {
        try
        {
            change();
            if (message is not null)
            {
                SetMessage(message);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
                                      or System.Text.Json.JsonException or ArgumentException)
        {
            _ = MessageBox.Show(this, $"The change was not saved.\n\n{ex.Message}", "LockHold",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        ReloadConfig();
    }

    private async Task StopServiceAsync()
    {
        var held = state?.Entries.Count(e => e.Status == HoldStatus.Held) ?? 0;
        var answer = MessageBox.Show(this,
            $"Stopping protection releases {held} lock{(held == 1 ? string.Empty : "s")}. Other programs can then " +
            "change or delete those files and folders until protection is started again.\n\nStop protection?",
            "Stop protection", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
        if (answer == DialogResult.Yes)
        {
            await RunServiceAsync(ServiceManager.StopAsync).ConfigureAwait(true);   // UI code: stay on the UI thread
        }
    }

    /// <summary>Runs a service action off the UI thread; commands stay disabled until it finishes.</summary>
    private async Task RunServiceAsync(Func<Task<string>> action)
    {
        busy = true;
        UpdateCommandState();
        SetMessage("working…");
        UseWaitCursor = true;
        try
        {
            SetMessage(await action().ConfigureAwait(true));   // continue on the UI thread
        }
        finally
        {
            UseWaitCursor = false;
            busy = false;
            PollService();
        }
    }

    private void SelectAll()
    {
        foreach (ListViewItem item in list.Items)
        {
            item.Selected = true;
        }
    }

    private void CopySelectedPaths()
    {
        var paths = SelectedPaths();
        if (paths.Count > 0)
        {
            Clipboard.SetText(string.Join(Environment.NewLine, paths));
        }
    }

    private void OpenContainingFolder()
    {
        if (list.SelectedItems.Count == 1)
        {
            using var _ = System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{PathOf(list.SelectedItems[0])}\"");
        }
    }

    private HashSet<string> SelectedPaths() =>
        list.SelectedItems.Cast<ListViewItem>().Select(PathOf).ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static string PathOf(ListViewItem item) => item.Tag as string ?? item.SubItems[1].Text;
}
