using System.Text.Json;
using System.Text.Json.Serialization;

namespace LockHold;

internal enum HoldStatus
{
    Held,
    Missing,
    Failed,

    /// <summary>"In use" is not selected for this entry; only other modes apply (see Modes).</summary>
    NotHeld,
}

/// <summary>What the service knows about one configured path; Modes has the result of every other mode.</summary>
internal sealed record EntryStatus(string Path, HoldStatus Status, int Error, DateTime Since, bool IsDirectory)
{
    public IReadOnlyList<ModeResult> Modes { get; init; } = [];
}

/// <summary>Published by the service to state.json so the UI never has to probe paths itself.</summary>
internal sealed record ServiceState(int ProcessId, DateTime Updated, IReadOnlyList<EntryStatus> Entries)
{
    internal void Save(string file)
    {
        var tmp = $"{file}.{Guid.NewGuid():N}.tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, StateJson.Default.ServiceState));
        try
        {
            File.Move(tmp, file, overwrite: true);
        }
        finally
        {
            File.Delete(tmp);
        }
    }

    internal static ServiceState? TryLoad(string file)
    {
        try
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return JsonSerializer.Deserialize(stream, StateJson.Default.ServiceState);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;   // missing or mid-replace: the caller keeps showing the previous state
        }
    }
}

[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true, PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(ServiceState))]
[JsonSerializable(typeof(ModeResult))]
internal sealed partial class StateJson : JsonSerializerContext;
