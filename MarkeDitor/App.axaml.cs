using System;
using System.IO;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using MarkeDitor.Services;

namespace MarkeDitor;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        InstallCrashHandlers();

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.MainWindow = new MainWindow(TryGetFilePathFromArgs(desktop.Args));

        base.OnFrameworkInitializationCompleted();
    }

    // Unsaved documents are snapshotted to the recovery folder as the user
    // types, so the priority on an unexpected exception is to keep the
    // process (and the editor contents) alive and to leave a trace.
    private static void InstallCrashHandlers()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            AppLog.Error("unhandled exception (fatal)", e.ExceptionObject as Exception);

        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            AppLog.Error("unobserved task exception", e.Exception);
            e.SetObserved();
        };

        // Avalonia 11.0 has no dispatcher-level exception hook (it arrived
        // in 11.1), so UI callbacks protect themselves: everything async
        // goes through MainWindow.RunSafeAsync or DebounceHelper.
    }

    private static string? TryGetFilePathFromArgs(string[]? args)
    {
        if (args == null) return null;
        foreach (var arg in args)
        {
            if (string.IsNullOrWhiteSpace(arg)) continue;
            if (arg.StartsWith("-")) continue;
            // On Windows '/' prefixes a CLI switch; on Linux it's an absolute
            // path (which is exactly what file managers pass on double-click).
            if (OperatingSystem.IsWindows() && arg.StartsWith("/")) continue;
            try
            {
                if (File.Exists(arg)) return Path.GetFullPath(arg);
            }
            catch { /* skip */ }
        }
        return null;
    }
}
