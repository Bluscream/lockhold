using System.Diagnostics;

namespace LockHold;

internal static class ExternalTool
{
    /// <summary>Runs a tool without a window and returns exit code + combined output (stdout and stderr).</summary>
    internal static (int Code, string Output) Run(string exe, IEnumerable<string> args, TimeSpan timeout)
    {
        var psi = new ProcessStartInfo(exe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var a in args)
        {
            psi.ArgumentList.Add(a);
        }

        using var p = Process.Start(psi) ?? throw new InvalidOperationException($"{exe} did not start");
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(timeout))
        {
            p.Kill(entireProcessTree: true);
            return (-1, $"{Path.GetFileName(exe)} timed out after {timeout.TotalSeconds:0} s");
        }

        return (p.ExitCode, (stdout.Result + stderr.Result).Replace("\0", string.Empty, StringComparison.Ordinal).Trim());
    }
}
