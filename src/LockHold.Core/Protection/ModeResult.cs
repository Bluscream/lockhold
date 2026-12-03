namespace LockHold;

/// <summary>Outcome of one protection mode for one path, shown in the UI's tooltip/status.</summary>
internal sealed record ModeResult(string Mode, bool Ok, string Detail);

internal static class ModeNames
{
    internal const string Hold = "In use";
    internal const string DenyAcl = "Permissions";
    internal const string Placeholder = "Placeholder";
    internal const string BlockLoad = "No loading";
    internal const string BlockNewExecutables = "No new programs";
    internal const string Hide = "Hidden";
    internal const string ControlledFolder = "Controlled folder";
    internal const string Notify = "Notify";
    internal const string Vault = "Vault";
}
