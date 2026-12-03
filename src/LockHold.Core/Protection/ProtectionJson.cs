using System.Text.Json.Serialization;

namespace LockHold;

/// <summary>What a system-wide mode last applied (WDAC policy id / Sysmon folders), persisted in the data dir.</summary>
internal sealed record AppliedSet(string? Id, IReadOnlyList<string> Paths);

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(Dictionary<string, string>))]
[JsonSerializable(typeof(Dictionary<string, int>))]
[JsonSerializable(typeof(CfaState))]
[JsonSerializable(typeof(Alert))]
[JsonSerializable(typeof(AppliedSet))]
[JsonSerializable(typeof(IReadOnlyList<string>))]
internal sealed partial class ProtectionJson : JsonSerializerContext;
