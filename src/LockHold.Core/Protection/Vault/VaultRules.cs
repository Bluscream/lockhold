namespace LockHold;

/// <summary>Who may see, open and change what in one vault.</summary>
internal sealed class VaultRules(bool visible, bool accessible, IReadOnlyList<string> allowedPrograms)
{
    /// <summary>Allowed programs match by file name ("explorer.exe") or by full path.</summary>
    internal bool IsAllowed(string imagePath)
    {
        if (string.IsNullOrEmpty(imagePath))
        {
            return false;
        }

        var dos = AlertWatcher.DeviceToDos(imagePath);
        var name = Path.GetFileName(dos);
        return allowedPrograms.Any(a => a.Contains('\\', StringComparison.Ordinal)
            ? string.Equals(a, dos, StringComparison.OrdinalIgnoreCase)
            : string.Equals(a, name, StringComparison.OrdinalIgnoreCase));
    }

    internal bool MaySee(string image) => visible || IsAllowed(image);

    internal bool MayRead(string image) => accessible || IsAllowed(image);

    internal bool MayChange(string image) => IsAllowed(image);
}
