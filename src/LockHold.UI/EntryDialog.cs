using System.Diagnostics.CodeAnalysis;

namespace LockHold;

/// <summary>Path + protection modes, each with a short explanation of what it does and does not cover.</summary>
internal sealed class EntryDialog : Form
{
    private readonly TextBox pathBox = new() { Width = 440 };
    private readonly CheckBox hold = new() { Text = "&Keep in use (held open by the service)", AutoSize = true, Checked = true };
    private readonly CheckBox readable = new() { Text = "Other programs may still &read it", AutoSize = true, Margin = new Padding(24, 0, 0, 4) };
    private readonly CheckBox denyAcl = new() { Text = "&Deny changes via permissions", AutoSize = true };
    private readonly CheckBox placeholder = new() { Text = "&Placeholder: keep an empty, locked folder at this path", AutoSize = true };
    private readonly CheckBox blockLoad = new() { Text = "Block &loading as program or DLL (Windows App Control)", AutoSize = true };
    private readonly CheckBox blockNew = new() { Text = "Block &new programs/DLLs in this folder (Sysmon)", AutoSize = true };
    private readonly Label pathHint = new() { AutoSize = true, ForeColor = SystemColors.GrayText };

    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "All controls are added to the dialog's Controls tree, which the Form disposes.")]
    internal EntryDialog(string title, LockEntry? entry)
    {
        Text = title;
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = SystemFonts.MessageBoxFont ?? Font;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MinimizeBox = false;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(10);
        LoadEntry(entry);

        var layout = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, Dock = DockStyle.Fill };
        layout.Controls.AddRange([BuildPathRow(), pathHint, BuildModes(), BuildButtons()]);
        Controls.Add(layout);
        pathBox.TextChanged += (_, _) => UpdateApplicability();
        hold.CheckedChanged += (_, _) => readable.Enabled = hold.Checked;
        placeholder.CheckedChanged += (_, _) => UpdateApplicability();
        UpdateApplicability();
    }

    internal LockEntry? Result { get; private set; }

    private void LoadEntry(LockEntry? entry)
    {
        pathBox.Text = entry?.Path ?? string.Empty;
        var e = entry ?? new LockEntry(string.Empty, ShareMode.None);
        hold.Checked = e.Hold;
        readable.Checked = e.Share == ShareMode.Read;
        readable.Enabled = e.Hold;
        denyAcl.Checked = e.DenyAcl;
        placeholder.Checked = e.Placeholder;
        blockLoad.Checked = e.BlockLoad;
        blockNew.Checked = e.BlockNewExecutables;
    }

    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "Owned by the Controls tree.")]
    private FlowLayoutPanel BuildPathRow()
    {
        var browseFile = new Button { Text = "File…", AutoSize = true };
        browseFile.Click += (_, _) => Browse(folder: false);
        var browseFolder = new Button { Text = "Folder…", AutoSize = true };
        browseFolder.Click += (_, _) => Browse(folder: true);
        var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        row.Controls.AddRange([new Label { Text = "P&ath:", AutoSize = true, Padding = new Padding(0, 6, 0, 0) }, pathBox, browseFile, browseFolder]);
        return row;
    }

    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "Owned by the Controls tree.")]
    private GroupBox BuildModes()
    {
        var group = new GroupBox { Text = "Protection (choose one or more)", AutoSize = true, Padding = new Padding(10) };
        var flow = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, Dock = DockStyle.Fill, WrapContents = false };
        flow.Controls.AddRange([
            hold, Explain("Nobody can write, rename, move or delete it, not even SYSTEM or an administrator, while the LockHold service runs. " +
                          "A path that does not exist yet is locked as soon as it appears."),
            readable,
            denyAcl, Explain("Adds a deny rule for Everyone: no writing, no new files inside a folder, no attribute changes, no taking ownership. " +
                             "Stays in effect when the service stops. Does not stop deleting through the parent folder's rights, and an " +
                             "administrator can remove it, so combine with \"Keep in use\". The original permissions are restored when you untick it."),
            placeholder, Explain("Creates an empty folder with this name, so no file called like this can ever be written here (e.g. a DLL an " +
                                 "updater keeps restoring). With \"Keep in use\" the folder cannot be removed either. Not possible if a file already exists here."),
            blockLoad, Explain("Adds this path to LockHold's Windows App Control (WDAC) policy: Windows refuses to load it as a program or DLL, " +
                               "for every process, from now on. Everything else stays allowed. Survives reboots; removed when you untick it."),
            blockNew, Explain("Sysmon (Microsoft Sysinternals) deletes any new file with program content (.exe/.dll/.sys, also renamed ones) " +
                              "created in this folder (for a file entry: the folder it is in). Needs Sysmon set up by LockHold: System menu → Set up Sysmon…"),
        ]);
        group.Controls.Add(flow);
        return group;
    }

    private Label Explain(string text) => new()
    {
        Text = text,
        AutoSize = true,
        MaximumSize = new Size(LogicalToDeviceUnits(560), 0),
        ForeColor = SystemColors.GrayText,
        Margin = new Padding(LogicalToDeviceUnits(20), 0, 0, LogicalToDeviceUnits(8)),
    };

    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "Owned by the Controls tree.")]
    private FlowLayoutPanel BuildButtons()
    {
        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, AutoSize = true };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
        ok.Click += OkClicked;
        AcceptButton = ok;
        CancelButton = cancel;
        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Fill };
        buttons.Controls.AddRange([cancel, ok]);
        return buttons;
    }

    /// <summary>Disables modes that cannot apply to what is at the path right now, with the reason.</summary>
    private void UpdateApplicability()
    {
        var text = pathBox.Text.Trim().Trim('"');
        var isFile = text.Length > 0 && File.Exists(text);
        var isDir = text.Length > 0 && Directory.Exists(text);
        placeholder.Enabled = !isFile;
        if (isFile)
        {
            placeholder.Checked = false;
        }

        // On a placeholder (a folder named like the file) the rule still makes sense: should a real file
        // ever replace the folder, Windows refuses to load it.
        blockLoad.Enabled = !isDir || placeholder.Checked;
        if (!blockLoad.Enabled)
        {
            blockLoad.Checked = false;
        }

        var sysmon = SysmonRules.IsInstalled() && File.Exists(SysmonRules.MarkerFile(Paths.DataDir));
        pathHint.Text = (isFile ? "Existing file." : isDir ? "Existing folder." : text.Length > 0 ? "Does not exist yet." : string.Empty)
            + (isFile ? " (Placeholder needs a free path.)" : string.Empty)
            + (isDir && !placeholder.Checked ? " (Blocking loading applies to files or placeholders.)" : string.Empty)
            + (sysmon ? string.Empty : "  Sysmon is not set up yet.");
    }

    private void Browse(bool folder)
    {
        if (folder)
        {
            using var dlg = new FolderBrowserDialog { Description = "Folder to protect (the folder itself)", InitialDirectory = pathBox.Text };
            if (dlg.ShowDialog(this) == DialogResult.OK)
            {
                pathBox.Text = dlg.SelectedPath;
            }
        }
        else
        {
            using var dlg = new OpenFileDialog { Title = "File to protect", CheckFileExists = false, FileName = pathBox.Text };
            if (dlg.ShowDialog(this) == DialogResult.OK)
            {
                pathBox.Text = dlg.FileName;
            }
        }
    }

    private void OkClicked(object? sender, EventArgs e)
    {
        if (!hold.Checked && !denyAcl.Checked && !placeholder.Checked && !blockLoad.Checked && !blockNew.Checked)
        {
            _ = MessageBox.Show(this, "Choose at least one kind of protection.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            DialogResult = DialogResult.None;
            return;
        }

        try
        {
            Result = new LockEntry(ConfigStore.Normalize(pathBox.Text), hold.Checked && readable.Checked ? ShareMode.Read : ShareMode.None)
            {
                Hold = hold.Checked,
                DenyAcl = denyAcl.Checked,
                Placeholder = placeholder.Checked,
                BlockLoad = blockLoad.Checked,
                BlockNewExecutables = blockNew.Checked,
            };
        }
        catch (ArgumentException ex)
        {
            _ = MessageBox.Show(this, $"{ex.Message}\n\nEnter a full path such as C:\\folder\\file.dll.", Text,
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            DialogResult = DialogResult.None;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            pathBox.Dispose();
            hold.Dispose();
            readable.Dispose();
            denyAcl.Dispose();
            placeholder.Dispose();
            blockLoad.Dispose();
            blockNew.Dispose();
            pathHint.Dispose();
        }

        base.Dispose(disposing);
    }
}
