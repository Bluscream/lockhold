namespace LockHold;

/// <summary>
/// Keeps an empty folder at a path so that no file of that name can exist there (a program that wants
/// to write "x.dll" finds a folder called "x.dll" and fails). Combined with "In use" the folder itself
/// cannot be removed either.
/// </summary>
internal static class Placeholder
{
    internal static ModeResult Ensure(string path)
    {
        try
        {
            if (Native.Attributes(path) is { } a)
            {
                return LockProbe.IsDirectory(a)
                    ? new ModeResult(ModeNames.Placeholder, true, "placeholder folder present")
                    : new ModeResult(ModeNames.Placeholder, false, "a file exists at this path; move it away to use a placeholder");
            }

            _ = Directory.CreateDirectory(Native.ToExtended(path));
            return new ModeResult(ModeNames.Placeholder, true, "placeholder folder created");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new ModeResult(ModeNames.Placeholder, false, ex.Message);
        }
    }
}
