using System;
using Avalonia;
namespace MarkeDitor;

class Program
{
    [STAThread]
    public static void Main(string[] args) => BuildAvaloniaApp()
        .StartWithClassicDesktopLifetime(args);

    // MARKEDITOR_IME=1 forces the DBus input method on (e.g. to type CJK
    // text under a non-CJK locale); 0 forces it off.
    private static bool? ImeOverride() =>
        Environment.GetEnvironmentVariable("MARKEDITOR_IME") switch
        {
            "1" => true,
            "0" => false,
            _ => null,
        };

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            // Avalonia 11.0's X11 backend composes dead keys through Xlib and
            // then forwards the already-composed (keycode 0) event to IBus,
            // which reports it as handled: the character is lost, so "^" + "e"
            // types nothing. EnableIme defaults to true; null restores the
            // auto-detection (DBus IME only for CJK locales, where it is
            // required), and Xlib alone composes dead keys everywhere else.
            // AVALONIA_IM_MODULE=none still forces the IME off.
            .With(new X11PlatformOptions { EnableIme = ImeOverride() })
            .WithInterFont()
            .LogToTrace();
}
