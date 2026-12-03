using System.Diagnostics.CodeAnalysis;

namespace LockHold;

/// <summary>"Files &amp; Folders Setting" style dialog: path + what other programs may still do.</summary>
internal sealed class EntryDialog : Form
{
    private readonly TextBox pathBox = new() { Width = 420 };
    private readonly CheckBox readable = new() { Text = "&Readable (other programs may still read it)", AutoSize = true };

    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "All controls are added to the dialog's Controls tree, which the Form disposes.")]
    internal EntryDialog(string title, LockEntry? entry)
    {
        Text = title;
        AutoScaleMode = AutoScaleMode.Dpi;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MinimizeBox = false;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(10);
        pathBox.Text = entry?.Path ?? string.Empty;
        readable.Checked = entry?.Share == ShareMode.Read;

        var browseFile = new Button { Text = "File…", AutoSize = true };
        browseFile.Click += (_, _) => Browse(folder: false);
        var browseFolder = new Button { Text = "Folder…", AutoSize = true };
        browseFolder.Click += (_, _) => Browse(folder: true);
        var pathRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        pathRow.Controls.AddRange([new Label { Text = "&Path:", AutoSize = true, Padding = new Padding(0, 6, 0, 0) }, pathBox, browseFile, browseFolder]);

        var group = new GroupBox { Text = "While held, this file or folder will be:", AutoSize = true, Padding = new Padding(10) };
        var checks = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, Dock = DockStyle.Fill };
        checks.Controls.AddRange([
            readable,
            new CheckBox { Text = "Writable (always blocked while held)", AutoSize = true, Enabled = false },
            new CheckBox { Text = "Deletable / renamable (always blocked while held)", AutoSize = true, Enabled = false },
            new Label { Text = "A path that does not exist yet is locked as soon as it appears.", AutoSize = true, ForeColor = SystemColors.GrayText },
        ]);
        group.Controls.Add(checks);

        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, AutoSize = true };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
        ok.Click += OkClicked;
        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Fill };
        buttons.Controls.AddRange([cancel, ok]);

        var layout = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, Dock = DockStyle.Fill };
        layout.Controls.AddRange([pathRow, group, buttons]);
        Controls.Add(layout);
        AcceptButton = ok;
        CancelButton = cancel;
    }

    internal LockEntry? Result { get; private set; }

    private void Browse(bool folder)
    {
        if (folder)
        {
            using var dlg = new FolderBrowserDialog { Description = "Folder to hold (the folder itself, not its contents)", InitialDirectory = pathBox.Text };
            if (dlg.ShowDialog(this) == DialogResult.OK)
            {
                pathBox.Text = dlg.SelectedPath;
            }
        }
        else
        {
            using var dlg = new OpenFileDialog { Title = "File to hold", CheckFileExists = false, FileName = pathBox.Text };
            if (dlg.ShowDialog(this) == DialogResult.OK)
            {
                pathBox.Text = dlg.FileName;
            }
        }
    }

    private void OkClicked(object? sender, EventArgs e)
    {
        try
        {
            Result = new LockEntry(ConfigStore.Normalize(pathBox.Text), readable.Checked ? ShareMode.Read : ShareMode.None);
        }
        catch (ArgumentException ex)
        {
            _ = MessageBox.Show(this, $"{ex.Message}\n\nEnter a full path such as C:\\folder\\file.dll.", Text,
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            DialogResult = DialogResult.None;   // keep the dialog open
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            pathBox.Dispose();
            readable.Dispose();
        }

        base.Dispose(disposing);
    }
}
