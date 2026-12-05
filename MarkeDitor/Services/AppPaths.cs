namespace MarkeDitor.Services;

/// <summary>Per-user locations for settings, recovery snapshots and logs.</summary>
public static class AppPaths
{
    // DoNotVerify: by default GetFolderPath returns "" when the folder does
    // not exist yet (fresh account, sandbox), and every path below would
    // silently become relative to the current directory.
    public static string DataDir { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,
            Environment.SpecialFolderOption.DoNotVerify),
        "MarkeDitor");

    public static string RecoveryDir => Path.Combine(DataDir, "Recovery");
    public static string LogDir => Path.Combine(DataDir, "logs");
}
