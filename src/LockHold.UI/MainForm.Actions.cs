namespace LockHold;

internal sealed partial class MainForm
{
    private void AddFileClicked(object? sender, EventArgs e)
    {
        using var dlg = new OpenFileDialog { Multiselect = true, Title = "Files to keep in use" };
        if (dlg.ShowDialog(this) == DialogResult.OK)
        {
            AddPaths(dlg.FileNames);
        }
    }

    private void AddFolderClicked(object? sender, EventArgs e)
    {
        using var dlg = new FolderBrowserDialog { Description = "Folder to keep in use (the folder itself, not its contents)" };
        if (dlg.ShowDialog(this) == DialogResult.OK)
        {
            AddPaths([dlg.SelectedPath]);
        }
    }

    private void AddPaths(IEnumerable<string> paths)
    {
        var existing = config.Entries.Select(x => x.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var added = paths.Select(Path.GetFullPath).Where(existing.Add).Select(p => new LockEntry(p, ShareMode.None));
        SaveConfig(config with { Entries = [.. config.Entries, .. added] });
    }

    private void RemoveSelected()
    {
        var selected = SelectedPaths();
        if (selected.Count > 0)
        {
            SaveConfig(config with { Entries = [.. config.Entries.Where(x => !selected.Contains(x.Path))] });
        }
    }

    private void ToggleShare()
    {
        var selected = SelectedPaths();
        SaveConfig(config with
        {
            Entries = [.. config.Entries.Select(x => selected.Contains(x.Path)
                ? x with { Share = x.Share == ShareMode.None ? ShareMode.Read : ShareMode.None }
                : x)],
        });
    }

    private HashSet<string> SelectedPaths() =>
        list.SelectedItems.Cast<ListViewItem>().Select(i => i.Text).ToHashSet(StringComparer.OrdinalIgnoreCase);

    private void SaveConfig(LockConfig updated)
    {
        try
        {
            updated.Save(Paths.ConfigFile);
            config = updated;
            RefreshStatus();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _ = MessageBox.Show(this, ex.Message, "Saving config failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void ReloadConfig()
    {
        try
        {
            config = LockConfig.Load(Paths.ConfigFile);
        }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or UnauthorizedAccessException)
        {
            _ = MessageBox.Show(this, ex.Message, "Loading config failed", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void RunServiceAction(Func<string> action)
    {
        UseWaitCursor = true;
        try
        {
            AppendUiLog(action());
        }
        finally
        {
            UseWaitCursor = false;
            RefreshStatus();
        }
    }

    private void AppendUiLog(string text) =>
        logBox.AppendText($"[ui] {text}{Environment.NewLine}");
}
