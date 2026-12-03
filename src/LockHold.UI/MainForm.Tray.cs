using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;

namespace LockHold;

/// <summary>Tray icon, start hidden (--tray), and objecting to shutdown while protection is active.</summary>
internal sealed partial class MainForm
{
    private readonly NotifyIcon tray = new() { Text = "LockHold" };
    private readonly ToolStripMenuItem blockShutdownItem = new("&Block shutdown/restart while protection is active") { CheckOnClick = false };
    private readonly ToolStripMenuItem autostartItem = new("Start in &tray at logon") { CheckOnClick = false };
    private readonly ToolStripMenuItem trayStatus = new("LockHold") { Enabled = false };
    private readonly ToolStripMenuItem trayBlockShutdown = new("&Block shutdown") { CheckOnClick = false, ToolTipText = "Object to shutdown/restart while protection is active" };
    private bool startHidden;
    private bool exitRequested;
    private bool blockReasonSet;

    /// <summary>--tray: create the window (so it can object to shutdowns) but keep it hidden.</summary>
    internal void StartInTray() => startHidden = true;

    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "The context menu and its items are owned by the NotifyIcon, disposed in DisposeTray.")]
    private void BuildTray()
    {
        tray.Icon = AppIcon.Window ?? SystemIcons.Shield;
        var menu = new ContextMenuStrip();
        // Short labels keep the tray menu narrow; the main window's menus carry the long ones.
        var show = new ToolStripMenuItem("&Show", null, (_, _) => ShowFromTray()) { Font = new Font(menu.Font, FontStyle.Bold) };
        var exit = new ToolStripMenuItem("E&xit", null, (_, _) => ExitApp()) { ToolTipText = "Closes this window; protection keeps running." };
        menu.Items.AddRange([
            trayStatus,
            new ToolStripSeparator(),
            show,
            MenuItemFor(editCommands[0], withKeys: false, beforeRun: ShowFromTray, text: "Add &file…"),
            MenuItemFor(editCommands[1], withKeys: false, beforeRun: ShowFromTray, text: "Add f&older…"),
            new ToolStripSeparator(),
            MenuItemFor(cmdStart, withKeys: false, text: "&Start"),
            MenuItemFor(cmdStop, withKeys: false, beforeRun: ShowFromTray, text: "S&top"),
            MenuItemFor(cmdRestart, withKeys: false, text: "&Restart"),
            trayBlockShutdown,
            new ToolStripSeparator(),
            new ToolStripMenuItem("Open &log", null, (_, _) => OpenPath(Paths.LogFile)),
            new ToolStripMenuItem("Open &data folder", null, (_, _) => OpenPath(Paths.DataDir)),
            new ToolStripSeparator(),
            exit,
        ]);
        menu.ShowItemToolTips = true;
        menu.Opening += (_, _) => PollService();   // fresh status every time the menu opens
        tray.ContextMenuStrip = menu;
        tray.DoubleClick += (_, _) => ShowFromTray();
        tray.Visible = true;
        blockShutdownItem.Click += (_, _) => ToggleBlockShutdown();
        trayBlockShutdown.Click += (_, _) => ToggleBlockShutdown();
        autostartItem.Click += (_, _) => ToggleAutostart();
        FormClosing += OnFormClosing;
    }

    protected override void SetVisibleCore(bool value)
    {
        if (startHidden && value && !IsHandleCreated)
        {
            CreateHandle();      // window exists (receives WM_QUERYENDSESSION) but stays hidden
            OnFirstLoad();
            value = false;
        }

        base.SetVisibleCore(value);
    }

    private void ShowFromTray()
    {
        startHidden = false;
        Show();
        WindowState = FormWindowState.Normal;
        Activate();
    }

    private void ExitApp()
    {
        exitRequested = true;
        Close();
    }

    private bool ShutdownBlockingActive =>
        config.Settings.BlockShutdown && runState == ServiceRunState.Running
        && (state?.Entries.Count(e => e.Status == HoldStatus.Held) ?? 0) > 0;

    private void OnFormClosing(object? sender, FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.WindowsShutDown && ShutdownBlockingActive)
        {
            e.Cancel = true;   // WinForms answers WM_QUERYENDSESSION with FALSE; Windows shows our block reason
            SetMessage("shutdown/restart objected: protection is active");
            return;
        }

        // Closing the window keeps LockHold in the tray while it has to watch for shutdowns.
        if (e.CloseReason == CloseReason.UserClosing && !exitRequested && (config.Settings.BlockShutdown || autostartItem.Checked))
        {
            e.Cancel = true;
            Hide();
            tray.ShowBalloonTip(3000, "LockHold", "Still running in the tray (right-click for Exit).", ToolTipIcon.Info);
        }
    }

    /// <summary>Keeps the Windows block reason and the tray tooltip in line with the current state.</summary>
    private void UpdateShutdownBlock(int held)
    {
        var active = ShutdownBlockingActive;
        if (active && IsHandleCreated)
        {
            _ = ShutdownBlockReasonCreate(Handle, $"LockHold is protecting {held} path{(held == 1 ? string.Empty : "s")}. Stop protection first or choose Shut down anyway.");
            blockReasonSet = true;
        }
        else if (blockReasonSet && IsHandleCreated)
        {
            _ = ShutdownBlockReasonDestroy(Handle);
            blockReasonSet = false;
        }

        var text = $"LockHold: {runState}, {held} held{(active ? ", blocking shutdown" : string.Empty)}";
        tray.Text = text.Length > 63 ? text[..63] : text;   // NotifyIcon.Text is limited to 63 chars
        blockShutdownItem.Checked = trayBlockShutdown.Checked = config.Settings.BlockShutdown;
        trayStatus.Text = $"● {RunStateText()} · {held}/{config.Entries.Count} held";   // shutdown blocking: see its checkmark
        trayStatus.ForeColor = runState == ServiceRunState.Running ? Glyphs.Green : Glyphs.Red;
    }

    private string RunStateText() => runState switch
    {
        ServiceRunState.Running => "Running",
        ServiceRunState.Stopped => "Stopped",
        ServiceRunState.Pending => "Starting/stopping",
        _ => "Not installed",
    };

    private void ToggleBlockShutdown()
    {
        var on = !config.Settings.BlockShutdown;
        Mutate(() => store.SetSettings(config.Settings with { BlockShutdown = on }),
            on ? "shutdown blocking enabled" : "shutdown blocking disabled");
        if (on && !autostartItem.Checked && MessageBox.Show(this,
                "Objecting to a shutdown needs LockHold running in your session.\n\nStart LockHold in the tray at every logon?",
                "Block shutdown", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
        {
            ToggleAutostart();
        }
    }

    private void ToggleAutostart()
    {
        SetMessage(autostartItem.Checked ? TrayAutostart.Disable() : TrayAutostart.Enable());
        autostartItem.Checked = TrayAutostart.IsEnabled();
    }

    private void DisposeTray()
    {
        tray.Visible = false;
        tray.ContextMenuStrip?.Dispose();
        tray.Dispose();
        blockShutdownItem.Dispose();
        autostartItem.Dispose();
        trayStatus.Dispose();
        trayBlockShutdown.Dispose();
    }

    [LibraryImport("user32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ShutdownBlockReasonCreate(nint hwnd, string reason);

    [LibraryImport("user32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ShutdownBlockReasonDestroy(nint hwnd);
}
