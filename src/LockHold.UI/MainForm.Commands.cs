using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;

namespace LockHold;

internal sealed partial class MainForm
{
    private readonly List<UiCommand> commands = [];
    private UiCommand cmdEdit;
    private UiCommand cmdRemove;
    private UiCommand cmdUndo;
    private UiCommand cmdStart;
    private UiCommand cmdStop;
    private UiCommand cmdRestart;
    private UiCommand[] editCommands;

    /// <summary>One action shown as menu item, toolbar button and/or context item, enabled together.</summary>
    private sealed class UiCommand(string text, char glyph, Keys keys, Action run)
    {
        internal string Text { get; } = text;
        internal char Glyph { get; } = glyph;
        internal Keys Keys { get; } = keys;
        internal Action Run { get; } = run;
        internal List<ToolStripItem> Items { get; } = [];

        internal bool Enabled
        {
            set
            {
                foreach (var i in Items)
                {
                    i.Enabled = value;
                }
            }
        }
    }

    private UiCommand Cmd(string text, char glyph, Keys keys, Action run)
    {
        var c = new UiCommand(text, glyph, keys, run);
        commands.Add(c);
        return c;
    }

    /// <summary>Called once from the constructor, before any menu or toolbar is built.</summary>
    [MemberNotNull(nameof(cmdEdit), nameof(cmdRemove), nameof(cmdUndo), nameof(cmdStart), nameof(cmdStop), nameof(cmdRestart), nameof(editCommands))]
    private void CreateCommands()
    {
        var addFile = Cmd("Add &file…", Glyphs.AddFile, Keys.Insert, () => AddViaDialog(folder: false));
        var addFolder = Cmd("Add f&older…", Glyphs.AddFolder, Keys.Control | Keys.Insert, () => AddViaDialog(folder: true));
        var paste = Cmd("&Paste paths", Glyphs.Paste, Keys.Control | Keys.V, PasteFromClipboard);
        cmdEdit = Cmd("&Edit…", Glyphs.Edit, Keys.Enter, EditSelected);
        cmdRemove = Cmd("&Remove", Glyphs.Delete, Keys.Delete, RemoveSelected);
        cmdUndo = Cmd("&Undo remove", Glyphs.Undo, Keys.Control | Keys.Z, UndoRemove);
        cmdStart = Cmd("&Start protection", Glyphs.Play, Keys.None, () => _ = RunServiceAsync(ServiceManager.StartAsync));
        cmdStop = Cmd("S&top protection", Glyphs.Stop, Keys.None, () => _ = StopServiceAsync());
        cmdRestart = Cmd("&Restart protection", Glyphs.Restart, Keys.None, () => _ = RunServiceAsync(ServiceManager.RestartAsync));
        editCommands = [addFile, addFolder, paste];
    }

    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "Menu items are owned by the MenuStrip, which is in the Form's Controls tree.")]
    private MenuStrip BuildMenu()
    {
        var menu = new MenuStrip();
        var system = new ToolStripMenuItem("&System");
        system.DropDownItems.AddRange([
            MenuItemFor(cmdStart), MenuItemFor(cmdStop), MenuItemFor(cmdRestart), new ToolStripSeparator(),
            blockShutdownItem, autostartItem, new ToolStripSeparator(),
            new ToolStripMenuItem("&Notifications via ntfy…", null, (_, _) => EditNtfyUrl()),
            new ToolStripMenuItem("Set up S&ysmon…", null, (_, _) => SetupSysmon()),
            new ToolStripMenuItem("Remove Sysmon", null, (_, _) => RemoveSysmon()),
            new ToolStripSeparator(),
            new ToolStripMenuItem("Open &log file", null, (_, _) => OpenPath(Paths.LogFile)),
            new ToolStripMenuItem("Open &data folder", null, (_, _) => OpenPath(Paths.DataDir)),
            new ToolStripSeparator(),
            new ToolStripMenuItem("E&xit", null, (_, _) => ExitApp()),
        ]);
        var files = new ToolStripMenuItem("&Files && Folders");
        files.DropDownItems.AddRange([
            MenuItemFor(editCommands[0]), MenuItemFor(editCommands[1]), MenuItemFor(editCommands[2]), new ToolStripSeparator(),
            MenuItemFor(cmdEdit), MenuItemFor(cmdRemove), MenuItemFor(cmdUndo), new ToolStripSeparator(),
            new ToolStripMenuItem("Select &all", null, (_, _) => SelectAll(), Keys.Control | Keys.A),
        ]);
        var view = new ToolStripMenuItem("&View");
        view.DropDownItems.AddRange([
            new ToolStripMenuItem("&Refresh", null, (_, _) => RefreshAll(), Keys.F5),
            followItem,
            new ToolStripMenuItem("&Clear activity", null, (_, _) => ClearLog()),
        ]);
        var help = new ToolStripMenuItem("&Help");
        help.DropDownItems.Add(new ToolStripMenuItem("&About LockHold", null, (_, _) => ShowAbout()));
        menu.Items.AddRange([system, files, view, help]);
        return menu;
    }

    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "Toolbar buttons are owned by the ToolStrip, which is in the Form's Controls tree.")]
    private ToolStrip BuildToolbar()
    {
        var size = LogicalToDeviceUnits(20);
        var bar = new ToolStrip { GripStyle = ToolStripGripStyle.Hidden, ImageScalingSize = new Size(size, size) };
        foreach (var c in new UiCommand?[] { cmdStart, cmdStop, null, editCommands[0], editCommands[1], editCommands[2], null, cmdEdit, cmdRemove, cmdUndo })
        {
            if (c is null)
            {
                _ = bar.Items.Add(new ToolStripSeparator());
                continue;
            }

            var color = c == cmdStart ? Glyphs.Green : c == cmdStop ? Glyphs.Red : SystemColors.ControlText;
            var plain = c.Text.Replace("&", string.Empty, StringComparison.Ordinal);
            var b = new ToolStripButton(plain.TrimEnd('…'), Glyphs.Render(c.Glyph, size, color))
            {
                DisplayStyle = ToolStripItemDisplayStyle.Image,
                ToolTipText = c.Keys == Keys.None ? plain : $"{plain} ({new KeysConverter().ConvertToString(c.Keys)})",
            };
            b.Click += (_, _) => c.Run();
            c.Items.Add(b);
            _ = bar.Items.Add(b);
        }

        return bar;
    }

    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "Items are owned by the context menu, which the list (Controls tree) disposes.")]
    private ContextMenuStrip BuildContextMenu()
    {
        var menu = new ContextMenuStrip();
        menu.Items.AddRange([
            MenuItemFor(cmdEdit, withKeys: false), MenuItemFor(cmdRemove, withKeys: false), new ToolStripSeparator(),
            new ToolStripMenuItem("&Copy path", null, (_, _) => CopySelectedPaths()),
            new ToolStripMenuItem("Open containing &folder", null, (_, _) => OpenContainingFolder()),
        ]);
        return menu;
    }

    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "The glyph image is registered in c.Items and disposed in DisposeCommands; the item joins a menu.")]
    private ToolStripMenuItem MenuItemFor(UiCommand c, bool withKeys = true, Action? beforeRun = null, string? text = null)
    {
        var size = LogicalToDeviceUnits(16);
        var item = new ToolStripMenuItem(text ?? c.Text, Glyphs.Render(c.Glyph, size, SystemColors.ControlText), (_, _) =>
        {
            beforeRun?.Invoke();   // e.g. from the tray: show the window first so dialogs are not hidden behind others
            c.Run();
        });
        // Insert/Delete/Enter as menu shortcuts would steal keys from the edit dialog; they are handled in OnKeyDown.
        if (withKeys && c.Keys != Keys.None)
        {
            item.ShortcutKeyDisplayString = new KeysConverter().ConvertToString(c.Keys);
        }

        c.Items.Add(item);
        return item;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        var target = commands.FirstOrDefault(c => c.Keys != Keys.None && c.Keys == e.KeyData && c.Items.Any(i => i.Enabled));
        var inTextBox = ActiveControl is TextBoxBase;
        if (target is not null && !(inTextBox && e.KeyData is (Keys.Control | Keys.V) or Keys.Delete))
        {
            target.Run();
            e.Handled = true;
            e.SuppressKeyPress = true;
        }

        base.OnKeyDown(e);
    }

    private void UpdateCommandState()
    {
        var editable = configReadable && !busy;
        var selection = list.SelectedItems.Count;
        foreach (var c in editCommands)
        {
            c.Enabled = editable;
        }

        cmdEdit.Enabled = editable && selection == 1;
        cmdRemove.Enabled = editable && selection > 0;
        cmdUndo.Enabled = editable && lastRemoved.Count > 0;
        var installed = runState != ServiceRunState.NotInstalled && !busy;
        cmdStart.Enabled = installed && runState == ServiceRunState.Stopped;
        cmdStop.Enabled = installed && runState == ServiceRunState.Running;
        cmdRestart.Enabled = installed && runState == ServiceRunState.Running;
    }

    private static void OpenPath(string path)
    {
        if (File.Exists(path) || Directory.Exists(path))
        {
            using var _ = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
    }

    private void ShowAbout()
    {
        var version = Application.ProductVersion.Split('+')[0];
        _ = MessageBox.Show(this,
            $"LockHold {version}\n\nKeeps files and folders in use so other programs cannot write, rename or delete them, " +
            "not even SYSTEM or an administrator, for as long as the LockHold service runs.\n\n" +
            $"Config: {Paths.ConfigFile}\nLog: {Paths.LogFile}",
            "About LockHold", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private void DisposeCommands()
    {
        foreach (var item in commands.SelectMany(c => c.Items))
        {
            item.Image?.Dispose();
        }
    }
}
