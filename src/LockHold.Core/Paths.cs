namespace LockHold;

internal static class Paths
{
    internal const string ServiceName = "LockHold";

    internal static string DataDir { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "LockHold");

    internal static string ConfigFile { get; } = Path.Combine(DataDir, "config.json");

    internal static string StateFile { get; } = Path.Combine(DataDir, "state.json");

    internal static string LogFile { get; } = Path.Combine(DataDir, "lockhold.log");
}
