using System.Text.Json;

namespace LockHold;

/// <summary>
/// "Controlled Folder Access" mode (Microsoft Defender). CFA is system-wide: while any entry uses it,
/// CFA is switched on (which also protects Windows' default folders such as Documents) and the LockHold
/// service is added to the allowed apps. The CFA mode that was set before, and exactly the folders/app
/// LockHold added, are restored/removed when no entry uses it any more. Verified behaviour: CFA blocks
/// changes to and deletion of existing files by untrusted programs; it does not stop new files.
/// </summary>
internal sealed class CfaGuard(string dataDir, Action<string> log)
{
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan RetryAfterError = TimeSpan.FromMinutes(5);
    private readonly string stateFile = Path.Combine(dataDir, "cfa.json");
    private CfaState? state = Load(Path.Combine(dataDir, "cfa.json"));
    private string? lastError;
    private DateTime lastAttemptAt;

    internal ModeResult Apply(IReadOnlyCollection<string> folders)
    {
        var wanted = folders.Order(StringComparer.OrdinalIgnoreCase).ToList();
        if (state is null && wanted.Count == 0)
        {
            return Ok("not needed");
        }

        if (state is not null && wanted.SequenceEqual(state.Folders, StringComparer.OrdinalIgnoreCase) && lastError is null)
        {
            return Ok($"protects {wanted.Count} folder(s)");
        }

        if (lastError is not null && DateTime.Now - lastAttemptAt < RetryAfterError)
        {
            return new ModeResult(ModeNames.ControlledFolder, false, lastError);
        }

        lastAttemptAt = DateTime.Now;
        var previous = state ?? new CfaState(ReadMode(), []);
        var add = wanted.Except(previous.Folders, StringComparer.OrdinalIgnoreCase).ToList();
        var remove = previous.Folders.Except(wanted, StringComparer.OrdinalIgnoreCase).ToList();
        var engage = wanted.Count > 0;
        var script = BuildScript(add, remove, engage ? 1 : previous.PreviousMode, engage, Environment.ProcessPath ?? string.Empty);
        var (code, output) = RunPowerShell(script);
        if (code != 0)
        {
            lastError = $"Defender refused the change: {(output.Length > 300 ? output[^300..] : output)}";
            log($"controlled folder access: {lastError}");
            return new ModeResult(ModeNames.ControlledFolder, false, lastError);
        }

        lastError = null;
        state = engage ? previous with { Folders = wanted } : null;
        if (state is null)
        {
            File.Delete(stateFile);
            log($"controlled folder access: LockHold folders removed, CFA mode restored to {previous.PreviousMode}");
            return Ok("not needed");
        }

        File.WriteAllText(stateFile, JsonSerializer.Serialize(state, ProtectionJson.Default.CfaState));
        log($"controlled folder access: on, protecting {wanted.Count} folder(s) (was mode {previous.PreviousMode})");
        return Ok($"protects {wanted.Count} folder(s)");
    }

    private static ModeResult Ok(string detail) => new(ModeNames.ControlledFolder, true, detail);

    private static int ReadMode()
    {
        var (code, output) = RunPowerShell("(Get-MpPreference).EnableControlledFolderAccess");
        return code == 0 && int.TryParse(output.Trim().Split('\n')[^1], out var m) ? m : 0;
    }

    private static string Quote(string s) => "'" + s.Replace("'", "''", StringComparison.Ordinal) + "'";

    private static string BuildScript(List<string> add, List<string> remove, int mode, bool engage, string serviceExe)
    {
        var lines = new List<string> { "$ErrorActionPreference = 'Stop'" };
        lines.AddRange(add.Select(f => $"Add-MpPreference -ControlledFolderAccessProtectedFolders {Quote(f)}"));
        lines.AddRange(remove.Select(f => $"Remove-MpPreference -ControlledFolderAccessProtectedFolders {Quote(f)}"));
        if (serviceExe.Length > 0)
        {
            lines.Add(engage
                ? $"Add-MpPreference -ControlledFolderAccessAllowedApplications {Quote(serviceExe)}"
                : $"Remove-MpPreference -ControlledFolderAccessAllowedApplications {Quote(serviceExe)}");
        }

        lines.Add($"Set-MpPreference -EnableControlledFolderAccess {mode switch { 1 => "Enabled", 2 => "AuditMode", 3 => "BlockDiskModificationOnly", 4 => "AuditDiskModificationOnly", _ => "Disabled" }}");
        lines.Add("(Get-MpPreference).EnableControlledFolderAccess");
        return string.Join("; ", lines);
    }

    private static (int Code, string Output) RunPowerShell(string command) =>
        ExternalTool.Run(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
            ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command", command], Timeout);

    private static CfaState? Load(string file)
    {
        try
        {
            return File.Exists(file) ? JsonSerializer.Deserialize(File.ReadAllText(file), ProtectionJson.Default.CfaState) : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            return null;
        }
    }
}

/// <summary>CFA mode before LockHold engaged it, and the folders LockHold added.</summary>
internal sealed record CfaState(int PreviousMode, IReadOnlyList<string> Folders);
