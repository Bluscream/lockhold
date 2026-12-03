using System.Text.Json;

namespace LockHold;

/// <summary>
/// "No loading" mode: one Windows App Control (WDAC) policy named "LockHold" = Microsoft's AllowAll
/// template + user-mode code integrity + one deny FilePath rule per path. Everything else stays allowed;
/// script enforcement is disabled so PowerShell keeps FullLanguage. Built with the ConfigCI cmdlets of
/// Windows PowerShell 5.1 and deployed with CiTool, both of which take effect without a reboot. A new
/// policy is deployed before the old one is removed, so there is no unprotected gap.
/// </summary>
internal sealed class WdacPolicy(string dataDir, Action<string> log)
{
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(2);
    private readonly string stateFile = Path.Combine(dataDir, "wdac.json");
    private AppliedSet applied = LoadState(Path.Combine(dataDir, "wdac.json"));
    private static readonly TimeSpan RetryAfterError = TimeSpan.FromMinutes(5);
    private string? lastError;
    private List<string> lastAttempt = [];
    private DateTime lastAttemptAt;

    internal ModeResult Apply(IReadOnlyCollection<string> paths)
    {
        var wanted = paths.Order(StringComparer.OrdinalIgnoreCase).ToList();
        if (wanted.SequenceEqual(applied.Paths, StringComparer.OrdinalIgnoreCase) && lastError is null)
        {
            return Result();
        }

        // Building a policy starts PowerShell; after a failure do not retry the same set every 10 s.
        if (lastError is not null && wanted.SequenceEqual(lastAttempt, StringComparer.OrdinalIgnoreCase)
            && DateTime.Now - lastAttemptAt < RetryAfterError)
        {
            return Result();
        }

        lastAttempt = wanted;
        lastAttemptAt = DateTime.Now;

        try
        {
            string? newId = null;
            if (wanted.Count > 0)
            {
                newId = Deploy(wanted);
            }

            if (applied.Id is { } oldId)
            {
                _ = ExternalTool.Run(CiTool, ["--remove-policy", oldId, "-json"], Timeout);
            }

            applied = new AppliedSet(newId, wanted);
            File.WriteAllText(stateFile, JsonSerializer.Serialize(applied, ProtectionJson.Default.AppliedSet));
            lastError = null;
            log(newId is null ? "app control: LockHold policy removed" : $"app control: policy {newId} blocks loading {wanted.Count} file(s)");
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            if (lastError != ex.Message)
            {
                log($"app control: policy not deployed: {ex.Message}");
            }

            lastError = ex.Message;
        }

        return Result();
    }

    private ModeResult Result() => lastError is null
        ? new ModeResult(ModeNames.BlockLoad, true, applied.Id is null ? "no policy needed" : $"blocked by App Control policy {applied.Id}")
        : new ModeResult(ModeNames.BlockLoad, false, lastError);

    private static string CiTool => Path.Combine(Environment.SystemDirectory, "CiTool.exe");

    private string Deploy(List<string> paths)
    {
        var work = Directory.CreateDirectory(Path.Combine(dataDir, "wdac-work")).FullName;
        var pathsFile = Path.Combine(work, "paths.json");
        var script = Path.Combine(work, "build.ps1");
        File.WriteAllText(pathsFile, JsonSerializer.Serialize(paths, ProtectionJson.Default.IReadOnlyListString));
        File.WriteAllText(script, BuildScript);
        var ps = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
        var (code, output) = ExternalTool.Run(ps, ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", script, pathsFile, work], Timeout);
        var id = output.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("POLICY ", StringComparison.Ordinal))?[7..];
        if (code != 0 || id is null)
        {
            throw new InvalidOperationException($"building the policy failed: {Tail(output)}");
        }

        var (deployCode, deployOutput) = ExternalTool.Run(CiTool, ["--update-policy", Path.Combine(work, $"{id}.cip"), "-json"], Timeout);
        if (deployCode != 0 || !deployOutput.Contains("\"OperationResult\":0", StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"CiTool refused the policy: {Tail(deployOutput)}");
        }

        return id;
    }

    private static string Tail(string s) => s.Length > 400 ? s[^400..] : s;

    private static AppliedSet LoadState(string file)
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

    // Verified on Windows 11 Pro: AllowAll + options 0/11/18, enforced (option 3 removed), refuses exactly
    // the listed files, leaves everything else and PowerShell's language mode alone.
    private const string BuildScript = """
        param([string]$PathsFile, [string]$Work)
        $ErrorActionPreference = 'Stop'
        $paths = Get-Content -Raw -LiteralPath $PathsFile | ConvertFrom-Json
        $base = Join-Path $Work 'base.xml'
        $xml = Join-Path $Work 'policy.xml'
        Copy-Item (Join-Path $env:SystemRoot 'schemas\CodeIntegrity\ExamplePolicies\AllowAll.xml') $base -Force
        $rules = foreach ($p in $paths) { New-CIPolicyRule -FilePathRule $p -Deny }
        Merge-CIPolicy -PolicyPaths $base -Rules $rules -OutputFilePath $xml | Out-Null
        $id = (Set-CIPolicyIdInfo -FilePath $xml -PolicyName 'LockHold' -ResetPolicyID) -replace '.*\{(.+)\}.*', '{$1}'
        Set-RuleOption -FilePath $xml -Option 0
        Set-RuleOption -FilePath $xml -Option 3 -Delete
        Set-RuleOption -FilePath $xml -Option 11
        Set-RuleOption -FilePath $xml -Option 18
        ConvertFrom-CIPolicy -XmlFilePath $xml -BinaryFilePath (Join-Path $Work "$id.cip") | Out-Null
        "POLICY $id"
        """;
}
