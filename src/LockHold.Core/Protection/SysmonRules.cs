using System.Security;
using System.ServiceProcess;
using System.Text.Json;

namespace LockHold;

/// <summary>
/// "No new programs" mode via Sysmon's FileBlockExecutable: Sysmon removes any newly created file
/// with executable content (.exe/.dll/.sys, also when named .txt) in the listed folders, for every
/// process. LockHold only manages a Sysmon it installed itself ("sysmon-managed" marker); a Sysmon
/// that someone else configured is never touched. The config logs nothing except these blocks.
/// </summary>
internal sealed class SysmonRules(string dataDir, Action<string> log)
{
    internal const string ServiceName = "Sysmon64";
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(1);
    private readonly string stateFile = Path.Combine(dataDir, "sysmon.json");
    private AppliedSet applied = Load(Path.Combine(dataDir, "sysmon.json"));
    private string? lastError;

    internal static string MarkerFile(string dataDir) => Path.Combine(dataDir, "sysmon-managed");

    internal static string ConfigFile(string dataDir) => Path.Combine(dataDir, "sysmon-lockhold.xml");

    internal static bool IsInstalled()
    {
        try
        {
            using var sc = new ServiceController(ServiceName);
            _ = sc.Status;   // throws InvalidOperationException when the service does not exist
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    internal ModeResult Apply(IReadOnlyCollection<string> folders)
    {
        var wanted = folders.Order(StringComparer.OrdinalIgnoreCase).ToList();
        if (wanted.Count == 0 && applied.Paths.Count == 0)
        {
            return Ok("not needed");
        }

        if (!IsInstalled())
        {
            return Fail("Sysmon is not installed (System menu → Set up Sysmon…)");
        }

        if (!File.Exists(MarkerFile(dataDir)))
        {
            return Fail("Sysmon is installed but not managed by LockHold; LockHold does not change someone else's Sysmon config");
        }

        if (wanted.SequenceEqual(applied.Paths, StringComparer.OrdinalIgnoreCase) && lastError is null)
        {
            return Ok($"Sysmon blocks new executables in {wanted.Count} folder(s)");
        }

        File.WriteAllText(ConfigFile(dataDir), BuildConfig(wanted));
        var exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Sysmon64.exe");
        var (code, output) = ExternalTool.Run(exe, ["-c", ConfigFile(dataDir)], Timeout);
        if (code != 0)
        {
            return Fail($"Sysmon did not accept the config: {(output.Length > 300 ? output[^300..] : output)}");
        }

        applied = new AppliedSet(null, wanted);
        File.WriteAllText(stateFile, JsonSerializer.Serialize(applied, ProtectionJson.Default.AppliedSet));
        lastError = null;
        log($"sysmon: blocking new executables in {wanted.Count} folder(s)");
        return Ok($"Sysmon blocks new executables in {wanted.Count} folder(s)");
    }

    private static ModeResult Ok(string detail) => new(ModeNames.BlockNewExecutables, true, detail);

    private ModeResult Fail(string detail)
    {
        if (lastError != detail)
        {
            log($"sysmon: {detail}");
        }

        lastError = detail;
        return new ModeResult(ModeNames.BlockNewExecutables, false, detail);
    }

    /// <summary>Only the LockHold block rules; every noisy event type gets an empty include list (logs nothing).</summary>
    internal static string BuildConfig(IEnumerable<string> folders)
    {
        var rules = string.Concat(folders.Select(f =>
            $"\n        <TargetFilename condition=\"begin with\">{SecurityElement.Escape(f.TrimEnd('\\') + "\\")}</TargetFilename>"));
        return $"""
            <Sysmon schemaversion="4.90">
              <!-- Managed by LockHold. Changes are overwritten. -->
              <HashAlgorithms>SHA256</HashAlgorithms>
              <EventFiltering>
                <RuleGroup name="LockHold" groupRelation="or">
                  <FileBlockExecutable onmatch="include">{rules}
                  </FileBlockExecutable>
                </RuleGroup>
                <ProcessCreate onmatch="include" />
                <ProcessTerminate onmatch="include" />
                <NetworkConnect onmatch="include" />
                <DriverLoad onmatch="include" />
                <ImageLoad onmatch="include" />
                <FileCreate onmatch="include" />
                <FileCreateTime onmatch="include" />
                <RegistryEvent onmatch="include" />
                <DnsQuery onmatch="include" />
              </EventFiltering>
            </Sysmon>
            """;
    }

    private static AppliedSet Load(string file)
    {
        try
        {
            return File.Exists(file)
                ? JsonSerializer.Deserialize(File.ReadAllText(file), ProtectionJson.Default.AppliedSet) ?? new AppliedSet(null, [])
                : new AppliedSet(null, []);
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            return new AppliedSet(null, []);
        }
    }
}
