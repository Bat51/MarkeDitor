using Avalonia;
using Avalonia.Headless;
using MarkeDitor.Tests;

[assembly: AvaloniaTestApplication(typeof(TestAppBuilder))]

namespace MarkeDitor.Tests;

public static class TestAppBuilder
{
    // Nothing a test does may land in the real per-user data directory.
    [System.Runtime.CompilerServices.ModuleInitializer]
    internal static void RedirectLog() =>
        MarkeDitor.Services.AppLog.Directory =
            Path.Combine(Path.GetTempPath(), "markeditor-tests-logs");

    // The real App is used so the tests run against the same styles
    // (Fluent + AvaloniaEdit) as the shipped application. Without a classic
    // desktop lifetime it does not create the main window.
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>().UseHeadless(new AvaloniaHeadlessPlatformOptions());
}
