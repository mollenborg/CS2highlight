using Avalonia;
using System;

namespace CS2highlight;

class Program
{
    // Initialization code. Don't use any Avalonia, third-party APIs or any
    // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
    // yet and stuff might break.
    [STAThread]
    public static void Main(string[] args) => BuildAvaloniaApp()
        .StartWithClassicDesktopLifetime(args);

    // Avalonia configuration, don't remove; also used by visual designer.
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .With(new X11PlatformOptions { UseDBusFilePicker = !IsPlasma5 }) // Linux only
#if DEBUG
            .WithDeveloperTools()
#endif
            .WithInterFont()
            .LogToTrace();

    /// <summary>
    /// The "open" dialog of KDE Plasma 5 ignores the folder it is asked to start in, so there the GTK dialog is used.
    /// Plasma 6 and other desktops do as they are told.
    /// </summary>
    private static bool IsPlasma5 => Environment.GetEnvironmentVariable("KDE_SESSION_VERSION") == "5";
}
