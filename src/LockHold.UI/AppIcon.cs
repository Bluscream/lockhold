namespace LockHold;

internal static class AppIcon
{
    /// <summary>lockhold.ico from the assembly resources (independent of which host process runs us).</summary>
    internal static Icon? Window { get; } = Load();

    private static Icon? Load()
    {
        using var stream = typeof(AppIcon).Assembly.GetManifestResourceStream("LockHold.lockhold.ico");
        return stream is null ? null : new Icon(stream);
    }
}
