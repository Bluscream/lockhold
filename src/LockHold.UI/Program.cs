using System.Diagnostics;
using System.Runtime.InteropServices;

namespace LockHold;

internal static partial class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        // Single instance: two windows editing the same config would only confuse each other.
        using var mutex = new Mutex(initiallyOwned: true, @"Global\LockHold.UI", out var first);
        if (!first)
        {
            ActivateExisting();
            return;
        }

        ApplicationConfiguration.Initialize();
        using var form = new MainForm();
        if (args.Contains("--tray", StringComparer.OrdinalIgnoreCase))
        {
            form.StartInTray();
        }

        Application.Run(form);
    }

    private static void ActivateExisting()
    {
        using var self = Process.GetCurrentProcess();
        foreach (var p in Process.GetProcessesByName(self.ProcessName))
        {
            using (p)
            {
                if (p.Id != self.Id && p.MainWindowHandle != 0)
                {
                    _ = ShowWindow(p.MainWindowHandle, 9);   // SW_RESTORE
                    _ = SetForegroundWindow(p.MainWindowHandle);
                    return;
                }
            }
        }
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(nint hwnd);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ShowWindow(nint hwnd, int command);
}
