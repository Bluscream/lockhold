using System.Diagnostics.CodeAnalysis;

namespace LockHold;

/// <summary>Path + protection modes in two groups, each mode with a short explanation of what it covers.</summary>
internal sealed class EntryDialog : Form
{
    private readonly TextBox pathBox = new() { Width = 560 };
    private readonly CheckBox hold = new() { Text = "&Keep in use (held open by the service)", AutoSize = true, Checked = true };
    private readonly CheckBox readable = new() { Text = "Other programs may still &read it", AutoSize = true, Margin = new Padding(24, 0, 0, 4) };
    private readonly CheckBox denyAcl = new() { Text = "&Deny changes via permissions", AutoSize = true };
    private readonly CheckBox denyContents = new() { Text = "Also everything &inside (folders)", AutoSize = true, Margin = new Padding(24, 0, 0, 4) };
    private readonly CheckBox placeholder = new() { Text = "&Placeholder: keep an empty, locked folder here", AutoSize = true };
    private readonly CheckBox hide = new() { Text = "&Hide (hidden + system attributes)", AutoSize = true };
    private readonly CheckBox blockLoad = new() { Text = "Block &loading as program/DLL (App Control)", AutoSize = true };
    private readonly CheckBox blockNew = new() { Text = "Block &new programs/DLLs in the folder (Sysmon)", AutoSize = true };
    private readonly CheckBox cfa = new() { Text = "&Controlled Folder Access (Defender)", AutoSize = true };
    private readonly CheckBox notify = new() { Text = "N&otify me about blocked attempts", AutoSize = true };
    private readonly CheckBox vault = new() { Text = "&Vault: only allowed programs see and change it (ProjFS, folders)", AutoSize = true };
    private readonly CheckBox vaultVisible = new() { Text = "Others see the names", AutoSize = true, Margin = new Padding(24, 0, 0, 0) };
    private readonly CheckBox vaultAccessible = new() { Text = "Others may read the files", AutoSize = true, Margin = new Padding(24, 0, 0, 0) };
    private readonly TextBox allowedPrograms = new() { Width = 300, PlaceholderText = "explorer.exe; C:\\Games\\game.exe" };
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

        var groups = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        groups.Controls.AddRange([BuildLockGroup(), BuildWindowsGroup()]);
        var layout = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, Dock = DockStyle.Fill };
        layout.Controls.AddRange([BuildPathRow(), pathHint, groups, BuildButtons()]);
        Controls.Add(layout);
        pathBox.TextChanged += (_, _) => UpdateApplicability();
        hold.CheckedChanged += (_, _) => readable.Enabled = hold.Checked;
        denyAcl.CheckedChanged += (_, _) => UpdateApplicability();
        vault.CheckedChanged += (_, _) => UpdateApplicability();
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
        denyContents.Checked = e.DenyAclContents;
        placeholder.Checked = e.Placeholder;
        hide.Checked = e.Hide;
        blockLoad.Checked = e.BlockLoad;
        blockNew.Checked = e.BlockNewExecutables;
        cfa.Checked = e.ControlledFolder;
        notify.Checked = e.Notify;
        vault.Checked = e.Vault;
        vaultVisible.Checked = e.VaultVisible;
        vaultAccessible.Checked = e.VaultAccessible;
        allowedPrograms.Text = string.Join("; ", e.AllowedPrograms);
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

    private GroupBox BuildLockGroup() => Group("Lock the path",
        hold, Explain("Nobody can write, rename, move or delete it, not even SYSTEM or an admin, while the service runs. " +
                      "Locked as soon as it appears if it does not exist yet."),
        readable,
        denyAcl, Explain("Deny rule for Everyone: no writing, no new files in a folder, no attribute changes, no taking ownership. " +
                         "Stays when the service stops. Not: deleting via the parent folder, an admin removing it. Undone exactly."),
        denyContents,
        placeholder, Explain("An empty folder with this name, so no file of this name can ever appear here (e.g. a DLL an updater " +
                             "keeps restoring). Needs a free path."),
        hide, Explain("Explorer's default view no longer shows it. Cosmetic only: dir /a or any program still sees it. " +
                      "Original attributes restored."));

    private GroupBox BuildWindowsGroup() => Group("Windows protection features",
        blockLoad, Explain("LockHold's App Control (WDAC) policy: Windows refuses to load this file, or anything in this folder, " +
                           "as program or DLL, for every process. Everything else stays allowed. No reboot."),
        blockNew, Explain("Sysmon removes any new file with program content (.exe/.dll/.sys, also renamed) in the folder (for a file: " +
                          "its folder). Needs System → Set up Sysmon…"),
        cfa, Explain("Defender blocks untrusted programs from changing or deleting existing files in the folder. System-wide: " +
                     "switches CFA on, which also guards Documents, Pictures etc. Does not stop new files. Restored when unused."),
        notify, Explain("Tray notification (and ntfy, if set under System) when App Control, Sysmon or the permissions block " +
                        "something here. Attempts against \"Keep in use\" alone are not logged by Windows."),
        vault, Explain("The contents move into LockHold's protected store; Windows' Projected File System shows them only to the " +
                       "programs below. Everyone else cannot delete or rename them, overwrites are undone, and (unless ticked) " +
                       "the folder looks empty to them. While the service is stopped it looks empty to everyone; data stays safe."),
        vaultVisible, vaultAccessible, BuildAllowedRow());

    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "Owned by the Controls tree.")]
    private FlowLayoutPanel BuildAllowedRow()
    {
        var pick = new Button { Text = "Pick program…", AutoSize = true };
        pick.Click += (_, _) =>
        {
            using var dlg = new OpenFileDialog { Title = "Program with full access to the vault", Filter = "Programs (*.exe)|*.exe" };
            if (dlg.ShowDialog(this) == DialogResult.OK)
            {
                allowedPrograms.Text = string.Join("; ", ParsePrograms(allowedPrograms.Text).Append(dlg.FileName).Distinct(StringComparer.OrdinalIgnoreCase));
            }
        };
        var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(24, 2, 0, 6) };
        row.Controls.AddRange([new Label { Text = "Allowed:", AutoSize = true, Padding = new Padding(0, 6, 0, 0) }, allowedPrograms, pick]);
        return row;
    }

    private static string[] ParsePrograms(string text) =>
        text.Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "Owned by the Controls tree.")]
    private static GroupBox Group(string title, params Control[] controls)
    {
        var group = new GroupBox { Text = title, AutoSize = true, Padding = new Padding(10) };
        var flow = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, Dock = DockStyle.Fill, WrapContents = false };
        flow.Controls.AddRange(controls);
        group.Controls.Add(flow);
        return group;
    }

    private Label Explain(string text) => new()
    {
        Text = text,
        AutoSize = true,
        MaximumSize = new Size(LogicalToDeviceUnits(360), 0),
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

        denyContents.Enabled = denyAcl.Checked && !isFile;
        vault.Enabled = !isFile;
        if (isFile)
        {
            vault.Checked = false;
        }

        vaultVisible.Enabled = vaultAccessible.Enabled = allowedPrograms.Enabled = vault.Checked;
        var sysmon = SysmonRules.IsInstalled() && File.Exists(SysmonRules.MarkerFile(Paths.DataDir));
        pathHint.Text = (isFile ? "Existing file. (Placeholder needs a free path.)"
                : isDir ? (placeholder.Checked ? "Existing folder (placeholder)." : "Existing folder: App Control blocks everything inside it.")
                : text.Length > 0 ? "Does not exist yet." : string.Empty)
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
        if (vault.Checked && MessageBox.Show(this,
                "The folder's contents will be moved into LockHold's protected store (C:\\ProgramData\\LockHold\\vaults) and " +
                "shown only through the vault. Unticking the vault later moves everything back.\n\nNeeds the Windows feature " +
                "\"Windows Projected File System\". Continue?",
                "Vault", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
        {
            DialogResult = DialogResult.None;
            return;
        }

        if (!new[] { hold, denyAcl, placeholder, hide, blockLoad, blockNew, cfa, vault }.Any(c => c.Checked))
        {
            _ = MessageBox.Show(this, "Choose at least one kind of protection (Notify alone protects nothing).", Text,
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            DialogResult = DialogResult.None;
            return;
        }

        if (cfa.Checked && MessageBox.Show(this,
                "Controlled Folder Access is system-wide: LockHold switches it on, which also protects Documents, Pictures and other " +
                "default folders against untrusted programs (games or tools saving there may be blocked and need allowing in " +
                "Windows Security). It is restored when no entry uses it.\n\nContinue?",
                "Controlled Folder Access", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
        {
            DialogResult = DialogResult.None;
            return;
        }

        try
        {
            Result = new LockEntry(ConfigStore.Normalize(pathBox.Text), hold.Checked && readable.Checked ? ShareMode.Read : ShareMode.None)
            {
                Hold = hold.Checked,
                DenyAcl = denyAcl.Checked,
                DenyAclContents = denyAcl.Checked && denyContents.Checked,
                Placeholder = placeholder.Checked,
                Hide = hide.Checked,
                BlockLoad = blockLoad.Checked,
                BlockNewExecutables = blockNew.Checked,
                ControlledFolder = cfa.Checked,
                Notify = notify.Checked,
                Vault = vault.Checked,
                VaultVisible = vault.Checked && vaultVisible.Checked,
                VaultAccessible = vault.Checked && vaultAccessible.Checked,
                AllowedPrograms = vault.Checked ? [.. ParsePrograms(allowedPrograms.Text)] : [],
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
            denyContents.Dispose();
            placeholder.Dispose();
            hide.Dispose();
            blockLoad.Dispose();
            blockNew.Dispose();
            cfa.Dispose();
            notify.Dispose();
            vault.Dispose();
            vaultVisible.Dispose();
            vaultAccessible.Dispose();
            allowedPrograms.Dispose();
            pathHint.Dispose();
        }

        base.Dispose(disposing);
    }
}
