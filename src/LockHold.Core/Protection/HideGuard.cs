using System.Text.Json;

namespace LockHold;

/// <summary>
/// "Hide" mode: Hidden + System attributes, so Explorer's default view does not show the path. This is
/// cosmetic (dir /a, "show protected files" or any program still sees it). The original attributes are
/// saved and restored exactly when the mode is removed.
/// </summary>
internal sealed class HideGuard(string backupFile, Action<string> log)
{
    private const FileAttributes HideBits = FileAttributes.Hidden | FileAttributes.System;
    private readonly Dictionary<string, int> backups = Load(backupFile);

    internal IEnumerable<string> HiddenPaths => backups.Keys;

    internal ModeResult Apply(string path)
    {
        try
        {
            if (Native.Attributes(path) is not { } raw)
            {
                return new ModeResult(ModeNames.Hide, false, "path does not exist (yet)");
            }

            var attributes = (FileAttributes)raw;
            if (!backups.ContainsKey(path))
            {
                backups[path] = (int)attributes;
                Save();
            }

            if ((attributes & HideBits) != HideBits)
            {
                File.SetAttributes(Native.ToExtended(path), attributes | HideBits);
                log($"hide: {path} hidden");
            }

            return new ModeResult(ModeNames.Hide, true, "hidden + system attributes set");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new ModeResult(ModeNames.Hide, false, ex.Message);
        }
    }

    /// <summary>Restores the original attributes; false if that failed (it is retried on the next pass).</summary>
    internal bool Restore(string path)
    {
        if (!backups.TryGetValue(path, out var original))
        {
            return true;
        }

        try
        {
            if (Native.Attributes(path) is not null)
            {
                File.SetAttributes(Native.ToExtended(path), (FileAttributes)original);
                log($"hide: original attributes restored on {path}");
            }

            _ = backups.Remove(path);
            Save();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log($"hide: restoring {path} failed, will retry: {ex.Message}");
            return false;
        }
    }

    private static Dictionary<string, int> Load(string file)
    {
        try
        {
            return File.Exists(file)
                ? new Dictionary<string, int>(JsonSerializer.Deserialize(File.ReadAllText(file), ProtectionJson.Default.DictionaryStringInt32) ?? [],
                    StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            return new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        }
    }

    private void Save() => File.WriteAllText(backupFile, JsonSerializer.Serialize(backups, ProtectionJson.Default.DictionaryStringInt32));
}
