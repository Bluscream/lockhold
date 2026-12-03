using System.Diagnostics.CodeAnalysis;

namespace LockHold;

/// <summary>Path list + service controls + live log. The service reloads config.json on every save.</summary>
internal sealed partial class MainForm : Form
{
    private readonly ListView list = new() { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, AllowDrop = true };
    private readonly TextBox logBox = new() { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Font = new Font(FontFamily.GenericMonospace, 9f) };
    private readonly Label serviceLabel = new() { AutoSize = true, Padding = new Padding(0, 8, 12, 0) };
    private readonly System.Windows.Forms.Timer refreshTimer = new() { Interval = 2000 };
    private LockConfig config = LockConfig.Empty;

    internal MainForm()
    {
        Text = "LockHold";
        Width = 980;
        Height = 640;
        MinimumSize = new Size(640, 400);
        list.Columns.Add("Path", 560);
        list.Columns.Add("Type", 70);
        list.Columns.Add("Share", 70);
        list.Columns.Add("Status", 110);
        BuildLayout();
        list.DragEnter += (_, e) => e.Effect = e.Data?.GetDataPresent(DataFormats.FileDrop) == true ? DragDropEffects.Copy : DragDropEffects.None;
        list.DragDrop += (_, e) => AddPaths(e.Data?.GetData(DataFormats.FileDrop) as string[] ?? []);
        list.KeyDown += (_, e) => { if (e.KeyCode == Keys.Delete) { RemoveSelected(); } };
        refreshTimer.Tick += (_, _) => RefreshStatus();
        Load += (_, _) => { ReloadConfig(); RefreshStatus(); refreshTimer.Start(); };
    }

    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "Buttons, panels and the split container are added to Controls; the Form disposes its control tree.")]
    private void BuildLayout()
    {
        var pathBar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(6) };
        pathBar.Controls.AddRange([
            MakeButton("Add file…", AddFileClicked),
            MakeButton("Add folder…", AddFolderClicked),
            MakeButton("Remove", (_, _) => RemoveSelected()),
            MakeButton("Toggle share (None/Read)", (_, _) => ToggleShare()),
        ]);
        var serviceBar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(6) };
        serviceBar.Controls.AddRange([
            serviceLabel,
            MakeButton("Start", (_, _) => RunServiceAction(ServiceManager.Start)),
            MakeButton("Stop", (_, _) => RunServiceAction(ServiceManager.Stop)),
            MakeButton("Restart", (_, _) => RunServiceAction(ServiceManager.Restart)),
        ]);
        var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, SplitterDistance = 330 };
        split.Panel1.Controls.Add(list);
        split.Panel2.Controls.Add(logBox);
        Controls.Add(split);
        Controls.Add(serviceBar);
        Controls.Add(pathBar);
    }

    private static Button MakeButton(string text, EventHandler onClick)
    {
        var b = new Button { Text = text, AutoSize = true };
        b.Click += onClick;
        return b;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            refreshTimer.Dispose();
            list.Dispose();
            logBox.Dispose();
            serviceLabel.Dispose();
        }

        base.Dispose(disposing);
    }
}
