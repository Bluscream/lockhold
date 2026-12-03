using System.Diagnostics.CodeAnalysis;

namespace LockHold;

/// <summary>
/// Easy-File-Locker-style main window: menu bar, toolbar, entry list with Readable/Writable/
/// Deletable columns, activity log and status bar. Shows the service's own per-path state
/// (state.json) and never probes paths on the UI thread.
/// </summary>
internal sealed partial class MainForm : Form
{
    private readonly ConfigStore store = new(Paths.ConfigFile);
    private readonly ListView list = new()
    {
        Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HideSelection = false,
        GridLines = true, MultiSelect = true, ShowItemToolTips = true,
    };
    private readonly Label emptyHint = new()
    {
        Text = "Nothing is held yet.\r\nDrop files or folders here, press Insert, or paste with Ctrl+V.",
        AutoSize = false, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, ForeColor = SystemColors.GrayText,
    };
    private readonly Label banner = new()
    {
        Dock = DockStyle.Top, AutoSize = false, Height = 30, Visible = false, TextAlign = ContentAlignment.MiddleLeft,
        Padding = new Padding(8, 0, 8, 0), BackColor = Color.FromArgb(0xFF, 0xF4, 0xCE), ForeColor = Color.FromArgb(0x5C, 0x3C, 0x00),
    };
    private readonly ImageList statusImages = new() { ColorDepth = ColorDepth.Depth32Bit };
    private readonly StatusStrip statusStrip = new();
    private readonly ToolStripStatusLabel serviceStatus = new() { ImageAlign = ContentAlignment.MiddleLeft };
    private readonly ToolStripStatusLabel heldStatus = new();
    private readonly ToolStripStatusLabel messageStatus = new() { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
    private readonly System.Windows.Forms.Timer serviceTimer = new() { Interval = 2000 };
    private readonly FileSystemWatcher dataWatcher = new() { NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size };
    private LockConfig config = LockConfig.Empty;
    private ServiceState? state;
    private ServiceRunState runState = ServiceRunState.NotInstalled;
    private bool configReadable = true;
    private bool busy;

    internal MainForm()
    {
        Text = "LockHold";
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = SystemFonts.MessageBoxFont ?? Font;
        ClientSize = new Size(1080, 600);
        MinimumSize = new Size(640, 420);
        Icon = AppIcon.Window;
        KeyPreview = true;
        CreateCommands();
        BuildLayout();
        BuildTray();
        WireEvents();
    }

    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "Menus, toolbar, panels and split container join the Controls tree, which the Form disposes.")]
    private void BuildLayout()
    {
        foreach (var (name, width, align) in new[]
        {
            ("#", 40, HorizontalAlignment.Right), ("Path", 360, HorizontalAlignment.Left), ("Type", 64, HorizontalAlignment.Left),
            ("Protection", 190, HorizontalAlignment.Left),
            ("Readable", 74, HorizontalAlignment.Center), ("Writable", 74, HorizontalAlignment.Center),
            ("Deletable", 74, HorizontalAlignment.Center), ("Status", 200, HorizontalAlignment.Left),
        })
        {
            _ = list.Columns.Add(name, LogicalToDeviceUnits(width), align);
        }

        BuildStatusImages();
        list.SmallImageList = statusImages;
        list.Controls.Add(emptyHint);

        var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, FixedPanel = FixedPanel.Panel2 };
        split.Panel1.Controls.Add(list);
        split.Panel2.Controls.Add(BuildLogPanel());
        statusStrip.Items.AddRange([serviceStatus, heldStatus, messageStatus]);

        Controls.Add(split);
        Controls.Add(banner);
        Controls.Add(BuildToolbar());
        Controls.Add(BuildMenu());
        Controls.Add(statusStrip);
        Shown += (_, _) =>
        {
            split.SplitterDistance = Math.Max(120, split.Height - LogicalToDeviceUnits(170));
            RenderLog();   // ScrollToCaret before the window is visible has no effect
        };
    }

    private void BuildStatusImages()
    {
        var size = LogicalToDeviceUnits(16);
        statusImages.ImageSize = new Size(size, size);
        statusImages.Images.Add("held", Glyphs.Render(Glyphs.Lock, size, Glyphs.Green));
        statusImages.Images.Add("waiting", Glyphs.Render(Glyphs.Clock, size, SystemColors.GrayText));
        statusImages.Images.Add("failed", Glyphs.Render(Glyphs.Warning, size, Glyphs.Red));
        statusImages.Images.Add("off", Glyphs.Render(Glyphs.Lock, size, SystemColors.GrayText));
    }

    private void WireEvents()
    {
        list.DoubleClick += (_, _) => EditSelected();
        list.Resize += (_, _) => FitPathColumn();
        list.SelectedIndexChanged += (_, _) => UpdateCommandState();
        list.ContextMenuStrip = BuildContextMenu();
        serviceTimer.Tick += (_, _) => PollService();
        Load += (_, _) => OnFirstLoad();
        HandleCreated += (_, _) => ShellDrop.Enable(Handle);
    }

    private bool firstLoadDone;

    /// <summary>Runs once: from Load, or earlier from SetVisibleCore when started hidden in the tray.</summary>
    private void OnFirstLoad()
    {
        if (firstLoadDone)
        {
            return;
        }

        firstLoadDone = true;
        autostartItem.Checked = TrayAutostart.IsEnabled();
        ReloadConfig();
        ReloadState();
        PollService();
        LoadLogTail();
        ShowNewAlerts();   // first call only remembers the current end of alerts.jsonl
        StartWatching();
        serviceTimer.Start();
        FitPathColumn();
    }

    /// <summary>Path column takes the remaining width so there is no dead space right of Status.</summary>
    private void FitPathColumn()
    {
        var others = list.Columns.Cast<ColumnHeader>().Where(c => c.Index != 1).Sum(c => c.Width);
        list.Columns[1].Width = Math.Max(LogicalToDeviceUnits(200), list.ClientSize.Width - others - 4);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == Native.WmDropFiles)
        {
            AddPaths(ShellDrop.Files(m.WParam), "dropped");
            return;
        }

        base.WndProc(ref m);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            serviceTimer.Dispose();
            dataWatcher.Dispose();
            statusImages.Dispose();
            list.Dispose();
            emptyHint.Dispose();
            banner.Dispose();
            statusStrip.Dispose();
            serviceStatus.Dispose();
            heldStatus.Dispose();
            messageStatus.Dispose();
            DisposeLog();
            DisposeCommands();
            DisposeTray();
        }

        base.Dispose(disposing);
    }
}
