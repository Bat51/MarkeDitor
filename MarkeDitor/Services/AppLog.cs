namespace MarkeDitor.Services;

/// <summary>
/// Minimal append-only log in the user data directory. The install
/// directory is read-only under Flatpak and Program Files, so nothing is
/// ever written next to the executable.
/// </summary>
public static class AppLog
{
    private const long MaxBytes = 512 * 1024;
    private static readonly object Gate = new();

    /// <summary>Where the log goes; tests point it away from the user's data.</summary>
    public static string Directory { get; set; } = AppPaths.LogDir;

    public static string LogFile => Path.Combine(Directory, "markeditor.log");

    public static void Error(string context, Exception? ex) =>
        Write($"ERROR {context}: {ex}");

    public static void Info(string message) => Write($"INFO  {message}");

    private static void Write(string line)
    {
        try
        {
            lock (Gate)
            {
                System.IO.Directory.CreateDirectory(Directory);
                var file = LogFile;
                if (File.Exists(file) && new FileInfo(file).Length > MaxBytes)
                    File.Move(file, file + ".old", overwrite: true);
                File.AppendAllText(file, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {line}{Environment.NewLine}");
            }
        }
        catch
        {
            // Logging is the last resort: it must never throw itself.
        }
    }
}
