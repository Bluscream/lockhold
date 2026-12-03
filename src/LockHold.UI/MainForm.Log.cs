using System.Diagnostics.CodeAnalysis;
using System.Text;

namespace LockHold;

internal sealed partial class MainForm
{
    private const int MaxLogLines = 2000;
    private const int InitialTailBytes = 32 * 1024;
    private readonly TextBox logBox = new()
    {
        Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, WordWrap = false,
        BackColor = SystemColors.Window, Font = new Font(FontFamily.GenericMonospace, 9f),
    };
    private readonly ToolStripMenuItem followItem = new("&Follow activity") { Checked = true, CheckOnClick = true };
    private readonly CheckBox followBox = new() { Text = "&Follow", Checked = true, AutoSize = true };
    private readonly List<string> logLines = [];
    private readonly StringBuilder partialLine = new();
    private long logOffset;

    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "Header panel and label join the Controls tree, which the Form disposes.")]
    private Panel BuildLogPanel()
    {
        var header = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(2) };
        header.Controls.AddRange([new Label { Text = "Activity:", AutoSize = true, Padding = new Padding(0, 4, 8, 0) }, followBox]);
        followBox.CheckedChanged += (_, _) => SetFollow(followBox.Checked);
        followItem.CheckedChanged += (_, _) => SetFollow(followItem.Checked);
        var panel = new Panel { Dock = DockStyle.Fill };
        panel.Controls.Add(logBox);
        panel.Controls.Add(header);
        return panel;
    }

    private void SetFollow(bool on)
    {
        followBox.Checked = on;
        followItem.Checked = on;
        if (on)
        {
            RenderLog();
        }
    }

    /// <summary>Shows only the end of a big log at start instead of loading the whole file.</summary>
    private void LoadLogTail()
    {
        logOffset = File.Exists(Paths.LogFile) ? Math.Max(0, new FileInfo(Paths.LogFile).Length - InitialTailBytes) : 0;
        TailLog(skipFirstPartial: logOffset > 0);
    }

    private void TailLog(bool skipFirstPartial = false)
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
                partialLine.Clear();
            }

            _ = stream.Seek(logOffset, SeekOrigin.Begin);
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
            var text = reader.ReadToEnd();
            logOffset = stream.Position;   // not Length: lines appended meanwhile are read next time
            AppendLogText(text, skipFirstPartial);
        }
        catch (IOException ex)
        {
            SetMessage($"log not readable: {ex.Message}");
        }
    }

    private void AppendLogText(string text, bool skipFirstPartial)
    {
        _ = partialLine.Append(text);
        var all = partialLine.ToString().Replace("\r\n", "\n", StringComparison.Ordinal);
        var lastBreak = all.LastIndexOf('\n');
        if (lastBreak < 0)
        {
            return;   // no complete line yet; a chunk ending mid-line waits for the rest
        }

        var complete = all[..lastBreak].Split('\n');
        _ = partialLine.Clear().Append(all[(lastBreak + 1)..]);
        logLines.AddRange(skipFirstPartial ? complete.Skip(1) : complete);
        if (logLines.Count > MaxLogLines)
        {
            logLines.RemoveRange(0, logLines.Count - MaxLogLines);
        }

        if (followBox.Checked)
        {
            RenderLog();
        }
    }

    /// <summary>Only redraws while following, so selecting or scrolling in the log is never interrupted.</summary>
    private void RenderLog()
    {
        logBox.Text = string.Join(Environment.NewLine, logLines);
        logBox.SelectionStart = logBox.TextLength;
        logBox.ScrollToCaret();
    }

    private void ClearLog()
    {
        logLines.Clear();
        logBox.Clear();
    }

    private void DisposeLog()
    {
        logBox.Font.Dispose();
        logBox.Dispose();
        followItem.Dispose();
        followBox.Dispose();
    }
}
