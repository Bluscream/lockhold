namespace LockHold;

internal static class Paths
{
    internal const string ServiceName = "LockHold";
    internal const string ServiceExeName = "LockHold.Service.exe";

    internal static string DataDir { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "LockHold");

    internal static string ConfigFile { get; } = Path.Combine(DataDir, "config.json");

    internal static string LogFile { get; } = Path.Combine(DataDir, "lockhold.log");

    internal static string InstallDir { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "LockHold");

    internal static string InstalledServiceExe { get; } = Path.Combine(InstallDir, ServiceExeName);
}
