using System.Text.Json;
using System.Text.Json.Serialization;

namespace LockHold;

internal enum ShareMode
{
    None,
    Read,
}

internal sealed record LockEntry(string Path, ShareMode Share);

internal sealed record LockConfig(IReadOnlyList<LockEntry> Entries)
{
    internal static LockConfig Empty { get; } = new([]);

    internal static LockConfig Load(string file)
    {
        if (!File.Exists(file))
        {
            return Empty;
        }

        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return JsonSerializer.Deserialize(stream, ConfigJson.Default.LockConfig) ?? Empty;
    }

    internal void Save(string file)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file) ?? ".");
        var tmp = file + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, ConfigJson.Default.LockConfig));
        File.Move(tmp, file, overwrite: true);
    }
}

[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true)]
[JsonSerializable(typeof(LockConfig))]
internal sealed partial class ConfigJson : JsonSerializerContext;
