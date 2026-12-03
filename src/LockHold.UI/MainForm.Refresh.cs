namespace LockHold;

internal sealed partial class MainForm
{
    private long logOffset;

    private void RefreshStatus()
    {
        serviceLabel.Text = $"Service: {ServiceManager.State()}";
        var selected = SelectedPaths();
        list.BeginUpdate();
        try
        {
            list.Items.Clear();
            foreach (var entry in config.Entries)
            {
                var state = LockProbe.Check(entry.Path);
                var type = Directory.Exists(entry.Path) ? "folder" : File.Exists(entry.Path) ? "file" : "?";
                var item = new ListViewItem([entry.Path, type, entry.Share.ToString(), StateText(state)])
                {
                    ForeColor = state switch
                    {
                        LockState.Locked => Color.DarkGreen,
                        LockState.Missing => Color.Gray,
                        _ => Color.DarkRed,
                    },
                    Selected = selected.Contains(entry.Path),
                };
                _ = list.Items.Add(item);
            }
        }
        finally
        {
            list.EndUpdate();
        }

        TailLog();
    }

    private static string StateText(LockState state) => state switch
    {
        LockState.Locked => "LOCKED",
        LockState.NotLocked => "not locked",
        LockState.Missing => "missing",
        LockState.NoAccess => "no access",
        _ => "error",
    };

    /// <summary>Appends whatever the service wrote to the shared log since the last refresh.</summary>
    private void TailLog()
    {
        if (!File.Exists(Paths.LogFile))
        {
            return;
        }

        try
        {
            using var stream = new FileStream(Paths.LogFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length < logOffset)
            {
                logOffset = 0;   // rotated
            }

            _ = stream.Seek(logOffset, SeekOrigin.Begin);
            using var reader = new StreamReader(stream);
            var text = reader.ReadToEnd();
            logOffset = stream.Length;
            if (text.Length > 0)
            {
                logBox.AppendText(text.Replace("\n", Environment.NewLine, StringComparison.Ordinal).Replace("\r\r", "\r", StringComparison.Ordinal));
            }
        }
        catch (IOException ex)
        {
            AppendUiLog($"log read failed: {ex.Message}");
        }
    }
}
