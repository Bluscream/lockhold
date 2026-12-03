using System.Globalization;

namespace LockHold;

/// <summary>Appends timestamped lines to the shared log file; rotates at 1 MB.</summary>
internal sealed class FileLog(string file)
{
    private const long MaxBytes = 1024 * 1024;
    private readonly Lock gate = new();

    internal void Write(string message)
    {
        var line = string.Create(CultureInfo.InvariantCulture, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}{Environment.NewLine}");
        lock (gate)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file) ?? ".");
                if (File.Exists(file) && new FileInfo(file).Length > MaxBytes)
                {
                    File.Move(file, file + ".old", overwrite: true);
                }

                using var stream = new FileStream(file, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                using var writer = new StreamWriter(stream);
                writer.Write(line);
            }
            catch (IOException ex)
            {
                // The log is best effort; the service must keep holding locks even if it cannot log.
                Console.Error.WriteLine($"log write failed: {ex.Message}");
            }
        }
    }
}
