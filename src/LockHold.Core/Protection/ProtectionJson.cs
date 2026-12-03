using System.Text.Json.Serialization;

namespace LockHold;

/// <summary>What a system-wide mode last applied (WDAC policy id / Sysmon folders), persisted in the data dir.</summary>
internal sealed record AppliedSet(string? Id, IReadOnlyList<string> Paths);

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(Dictionary<string, string>))]
[JsonSerializable(typeof(Dictionary<string, int>))]
[JsonSerializable(typeof(CfaState))]
[JsonSerializable(typeof(Dictionary<string, VaultState>))]
[JsonSerializable(typeof(AppliedSet))]
[JsonSerializable(typeof(IReadOnlyList<string>))]
internal sealed partial class ProtectionJson : JsonSerializerContext;

/// <summary>alerts.jsonl needs exactly one JSON object per line: never indented.</summary>
[JsonSourceGenerationOptions(WriteIndented = false)]
[JsonSerializable(typeof(Alert))]
internal sealed partial class AlertJson : JsonSerializerContext;
